using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Chrome;
using Noqaro.Extensibility;
using Noqaro.Workbench.Bootstrap;
using Noqaro.Workbench.Shell.Localization;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench;

public partial class App : Avalonia.Application
{
    static App() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private readonly WorkbenchStartupOptions? _startupOptions;

    public App()
    {
    }

    internal App(WorkbenchStartupOptions startupOptions)
    {
        _startupOptions = startupOptions;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            StartWorkbenchAsync(desktop).ObserveBackground(
                ex => Trace.TraceError($"Workbench startup failed: {ex}"));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartWorkbenchAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var startup = _startupOptions
            ?? throw new InvalidOperationException("Workbench must be started via WorkbenchLauncher.");
        var launchOptions = startup.LaunchOptions;
        var product = launchOptions.Product;
        var homePath = startup.HomePath;
        var bridge = startup.SingleInstanceBridge;
        var splashStart = Stopwatch.GetTimestamp();
        var splashStrings = SplashStrings.ForLocale(WorkbenchLocales.ResolveEarlyLocaleTag(homePath));
        WorkbenchSplashWindow? splashWindow = null;
        WorkbenchRuntimeHost? runtimeHost = null;
        ActivationCoordinator? activation = null;
        IDisposable? appearance = null;

        void ReportProgress(string message, double progress)
        {
            Dispatcher.UIThread.Post(() => splashWindow?.UpdateProgress(message, progress));
        }

        try
        {
            // Kick off background host preparation immediately so it overlaps with first-window splash creation.
            var bgTask = WorkbenchRuntimeHost.PrepareBackgroundAsync(
                homePath,
                launchOptions,
                reportProgress: ReportProgress,
                strings: splashStrings,
                cancellationToken: CancellationToken.None);

            splashWindow = ShowSplash(product, splashStrings.Starting, launchOptions.WindowIconFactory?.Invoke());
            // Let the splash commit its first rendered frame while bgTask runs in parallel on the thread pool.
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Render);
            var splashMs = Stopwatch.GetElapsedTime(splashStart).TotalMilliseconds;

            var preparedBg = await bgTask;
            runtimeHost = await WorkbenchRuntimeHost.FinishOnUiThreadAsync(
                preparedBg,
                launchOptions,
                reportProgress: ReportProgress,
                strings: splashStrings,
                restoreSession: false,
                cancellationToken: CancellationToken.None);

            var logger = runtimeHost.Services.GetRequiredService<ILogger<App>>();
            ObservableSystem.RegisterUnhandledExceptionHandler(
                ex => logger.LogError(ex, "Unhandled R3 observable exception."));
            foreach (var (id, error) in runtimeHost.ActivationFailures)
                logger.LogError(error, "Could not activate extension {ExtensionId}.", id);

            var ui = runtimeHost.Services.GetRequiredService<IUiDispatcher>();
            appearance = runtimeHost.Services.GetRequiredService<ISettings>()
                .Observe(AppearanceSettings.Theme)
                .Subscribe(mode => ui.Post(() =>
                    RequestedThemeVariant = mode switch
                    {
                        ThemeMode.Light => ThemeVariant.Light,
                        ThemeMode.Dark => ThemeVariant.Dark,
                        _ => ThemeVariant.Default
                    }));

            var restoreCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var initialPayload = startup.InitialActivationPayload
                ?? WorkbenchLauncher.ExtractInitialActivationPayload(desktop.Args);
            activation = ActivationCoordinator.Start(
                runtimeHost.MainWindow,
                runtimeHost.Services,
                this,
                initialPayload,
                bridge,
                splashWindow,
                logger,
                restoreCompleted.Task);

            var session = new WorkbenchSession(runtimeHost, activation, appearance);
            var mainWindow = runtimeHost.MainWindow;
            var mainWindowClosed = false;
            var shuttingDown = 0;

            async Task ShutdownSessionAsync()
            {
                if (Interlocked.Exchange(ref shuttingDown, 1) != 0)
                    return;

                mainWindow.Closed -= OnMainWindowClosed;
                var restartRequested = runtimeHost.IsRestartRequested;
                try
                {
                    await session.DisposeAsync();
                    if (restartRequested)
                        startup.ApproveRestart();
                }
                finally
                {
                    desktop.Shutdown(0);
                }
            }

            void OnMainWindowClosed(object? sender, EventArgs e)
            {
                mainWindowClosed = true;
                Dispatcher.UIThread.Post(() =>
                    ShutdownSessionAsync().ObserveBackground(
                        ex => logger.LogError(ex, "Workbench shutdown failed.")));
            }

            mainWindow.Closed += OnMainWindowClosed;

            desktop.ShutdownRequested += (_, args) =>
            {
                if (Volatile.Read(ref shuttingDown) != 0)
                    return;

                args.Cancel = true;
                if (!mainWindowClosed)
                {
                    Dispatcher.UIThread.Post(mainWindow.Close);
                    return;
                }

                Dispatcher.UIThread.Post(() =>
                    ShutdownSessionAsync().ObserveBackground(
                        ex => logger.LogError(ex, "Workbench shutdown failed.")));
            };

            desktop.MainWindow = mainWindow;
            mainWindow.Show();

            var t = runtimeHost.StartupTimings;
            var totalMs = Stopwatch.GetElapsedTime(splashStart).TotalMilliseconds;
            LogStartupCompleted(
                logger,
                totalMs,
                splashMs,
                t.ServicesInitMs,
                t.ExtensionsActivateMs,
                t.WindowCreateMs);

            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Render);
            try
            {
                await runtimeHost.RestoreStartupSessionAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to restore startup session.");
            }
            finally
            {
                restoreCompleted.TrySetResult();
            }
        }
        catch
        {
            splashWindow?.Close();
            await DisposeDesktopAsync();
            throw;
        }

        async Task DisposeDesktopAsync()
        {
            appearance?.Dispose();
            if (activation is not null)
                await activation.DisposeAsync().ConfigureAwait(false);
            else if (bridge is not null)
                await bridge.DisposeAsync().ConfigureAwait(false);

            if (runtimeHost is not null)
                await runtimeHost.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static WorkbenchSplashWindow ShowSplash(
        ProductIdentity product,
        string? initialMessage = null,
        WindowIcon? windowIcon = null)
    {
        var window = new WorkbenchSplashWindow(product, initialMessage, windowIcon);
        window.Show();
        return window;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Workbench startup completed in {TotalMs:F0}ms (splash={SplashMs:F0}ms, services.init={ServicesInitMs:F0}ms, extensions.activate={ExtensionsActivateMs:F0}ms, window={WindowCreateMs:F0}ms)")]
    private static partial void LogStartupCompleted(
        ILogger logger,
        double totalMs,
        double splashMs,
        double servicesInitMs,
        double extensionsActivateMs,
        double windowCreateMs);
}
