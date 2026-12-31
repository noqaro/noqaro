using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Noqaro.Controls.Editor;
using Noqaro.Controls.Markdown;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Documents;
using Noqaro.Workbench.Features.Localization;
using Noqaro.Workbench.Shell.Windowing;
using R3;

namespace Noqaro.Workbench.Bootstrap;

internal sealed record StartupTimings(
    double ServicesInitMs,
    double ExtensionsActivateMs,
    double WindowCreateMs,
    double HostTotalMs);

internal sealed class WorkbenchRuntimeHost : IAsyncDisposable
{
    private readonly AppHome _home;
    private readonly bool _ownsHome;
    private readonly ServiceProvider _services;
    private readonly KernelSession _kernelSession;
    private readonly IDisposable? _localeRegistration;
    private int _disposed;

    private WorkbenchRuntimeHost(
        AppHome home,
        bool ownsHome,
        ExtensionService extensions,
        ServiceProvider services,
        KernelSession kernelSession,
        IDisposable? localeRegistration,
        MainWindow mainWindow,
        ImmutableArray<(string Id, Exception Error)> activationFailures,
        StartupTimings startupTimings)
    {
        _home = home;
        _ownsHome = ownsHome;
        Extensions = extensions;
        _services = services;
        _kernelSession = kernelSession;
        _localeRegistration = localeRegistration;
        MainWindow = mainWindow;
        ActivationFailures = activationFailures;
        StartupTimings = startupTimings;
    }

    public ExtensionService Extensions { get; }
    public ServiceProvider Services => _services;
    public MainWindow MainWindow { get; }
    public ImmutableArray<(string Id, Exception Error)> ActivationFailures { get; }
    public StartupTimings StartupTimings { get; }
    public bool IsRestartRequested => _services.GetRequiredService<WorkbenchLifetime>().IsRestartRequested;

    internal sealed class PreparedBackgroundHost(
        AppHome home,
        bool ownsHome,
        ServiceProvider services,
        KernelSession kernelSession,
        ExtensionService extensions,
        ImmutableArray<(string Id, Exception Error)> activationFailures,
        double servicesInitMs,
        double extensionsActivateMs)
    {
        public AppHome Home { get; } = home;
        public bool OwnsHome { get; } = ownsHome;
        public ServiceProvider Services { get; } = services;
        public KernelSession KernelSession { get; } = kernelSession;
        public ExtensionService Extensions { get; } = extensions;
        public ImmutableArray<(string Id, Exception Error)> ActivationFailures { get; } = activationFailures;
        public double ServicesInitMs { get; } = servicesInitMs;
        public double ExtensionsActivateMs { get; } = extensionsActivateMs;
    }

    public static Task<PreparedBackgroundHost> PrepareBackgroundAsync(
        string homePath,
        WorkbenchLaunchOptions launchOptions,
        Action<string, double>? reportProgress = null,
        SplashStrings? strings = null,
        CancellationToken cancellationToken = default) =>
        PrepareBackgroundAsync(
            new AppHome(homePath),
            ownsHome: true,
            launchOptions,
            reportProgress,
            strings,
            cancellationToken);

    public static Task<PreparedBackgroundHost> PrepareBackgroundAsync(
        AppHome home,
        bool ownsHome,
        WorkbenchLaunchOptions launchOptions,
        Action<string, double>? reportProgress = null,
        SplashStrings? strings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(launchOptions);
        var splash = strings ?? SplashStrings.ForLocale(null);
        var product = launchOptions.Product;

        return Task.Run(async () =>
        {
            reportProgress?.Invoke(splash.BuildingServices, 0.35);
            cancellationToken.ThrowIfCancellationRequested();

            var servicesStart = Stopwatch.GetTimestamp();
            var startupState = await KernelStartupState.LoadAsync(home, cancellationToken).ConfigureAwait(false);
            var services = new ServiceCollection();
            services.AddSingleton(home);
            services.AddSingleton(startupState);
            services.AddNoqaroWorkbench(launchOptions);
            launchOptions.ConfigureServices?.Invoke(services);

            var provider = services.BuildServiceProvider(CreateServiceProviderOptions());
            _ = provider.GetRequiredService<WorkbenchCompositionRoot.KernelProviderAnchor>();

            KernelSession? kernelSession = null;
            double servicesInitMs;
            ExtensionService extensions;
            ImmutableArray<(ExtensionId Id, Exception Error)> failures;
            double activateMs;
            try
            {
                kernelSession = await provider.InitializeKernelAsync(
                    loc => WorkbenchLocales.MountBuiltIn(loc, product),
                    cancellationToken).ConfigureAwait(false);
                servicesInitMs = Stopwatch.GetElapsedTime(servicesStart).TotalMilliseconds;

                reportProgress?.Invoke(splash.ActivatingExtensions, 0.72);
                var activateStart = Stopwatch.GetTimestamp();
                extensions = provider.GetRequiredService<ExtensionService>();
                failures = await extensions.StartAsync(cancellationToken).ConfigureAwait(false);
                activateMs = Stopwatch.GetElapsedTime(activateStart).TotalMilliseconds;
            }
            catch
            {
                if (kernelSession is not null)
                    await kernelSession.DisposeAsync().ConfigureAwait(false);
                await provider.DisposeAsync().ConfigureAwait(false);
                if (ownsHome)
                    await home.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return new PreparedBackgroundHost(
                home,
                ownsHome,
                provider,
                kernelSession,
                extensions,
                [.. failures.Select(static f => (f.Id.Value, f.Error))],
                servicesInitMs,
                activateMs);
        }, cancellationToken);
    }

    public static async Task<WorkbenchRuntimeHost> FinishOnUiThreadAsync(
        PreparedBackgroundHost bg,
        WorkbenchLaunchOptions launchOptions,
        Action<string, double>? reportProgress = null,
        SplashStrings? strings = null,
        bool restoreSession = true,
        CancellationToken cancellationToken = default)
    {
        var splash = strings ?? SplashStrings.ForLocale(null);
        var uiStart = Stopwatch.GetTimestamp();
        var localizationService = bg.Services.GetRequiredService<LocalizationService>();
        var localeRegistration = AttachAvaloniaLocalization(
            localizationService,
            bg.Services.GetRequiredService<ILogger<FluentResourceProvider>>());

        try
        {
            reportProgress?.Invoke(splash.OpeningWorkbench, 0.92);
            var windowStart = Stopwatch.GetTimestamp();
            var mainWindow = bg.Services.GetRequiredService<MainWindow>();
            if (launchOptions.WindowIconFactory?.Invoke() is { } windowIcon)
                mainWindow.Icon = windowIcon;
            if (restoreSession)
            {
                var restorer = bg.Services.GetRequiredService<TabSessionRestorer>();
                await restorer.RestoreStartupSessionAsync(cancellationToken);
            }
            var windowMs = Stopwatch.GetElapsedTime(windowStart).TotalMilliseconds;
            var totalMs = bg.ServicesInitMs + bg.ExtensionsActivateMs + Stopwatch.GetElapsedTime(uiStart).TotalMilliseconds;

            return new WorkbenchRuntimeHost(
                bg.Home,
                bg.OwnsHome,
                bg.Extensions,
                bg.Services,
                bg.KernelSession,
                localeRegistration,
                mainWindow,
                bg.ActivationFailures,
                new StartupTimings(bg.ServicesInitMs, bg.ExtensionsActivateMs, windowMs, totalMs));
        }
        catch
        {
            await DisposeCoreAsync(bg.Services, bg.KernelSession, localeRegistration, bg.Home, bg.OwnsHome).ConfigureAwait(false);
            throw;
        }
    }

    public Task RestoreStartupSessionAsync(CancellationToken cancellationToken = default) =>
        _services.GetRequiredService<TabSessionRestorer>().RestoreStartupSessionAsync(cancellationToken);

    public static Task<WorkbenchRuntimeHost> StartAsync(
        string homePath,
        WorkbenchLaunchOptions launchOptions,
        Action<string, double>? reportProgress = null,
        CancellationToken cancellationToken = default) =>
        StartAsync(new AppHome(homePath), ownsHome: true, launchOptions, reportProgress, cancellationToken);

    public static async Task<WorkbenchRuntimeHost> StartAsync(
        AppHome home,
        bool ownsHome,
        WorkbenchLaunchOptions launchOptions,
        Action<string, double>? reportProgress = null,
        CancellationToken cancellationToken = default)
    {
        var bg = await PrepareBackgroundAsync(home, ownsHome, launchOptions, reportProgress, strings: null, cancellationToken);
        return await FinishOnUiThreadAsync(bg, launchOptions, reportProgress, strings: null, restoreSession: true, cancellationToken);
    }

    private static ServiceProviderOptions CreateServiceProviderOptions() =>
#if DEBUG
        new()
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        };
#else
        new();
#endif

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try
        {
            await DisposeCoreAsync(_services, _kernelSession, _localeRegistration, _home, _ownsHome)
                .WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
        }
    }

    private static IDisposable? AttachAvaloniaLocalization(
        LocalizationService localization,
        ILogger? logger)
    {
        if (Avalonia.Application.Current is not { } app)
            return null;

        var provider = new FluentResourceProvider(localization, logger);
        app.Resources.MergedDictionaries.Add(provider);

        void SyncLocaleToUi(string localeTag)
        {
            var culture = ResolveControlCulture(localeTag);
            EditorLocalization.Culture = culture;
            MarkdownLocalization.Culture = culture;
            provider.NotifyLocaleChanged();
        }

        SyncLocaleToUi(localization.Current);
        var subscription = localization.Subscribe(
            active => Dispatcher.UIThread.Post(() => SyncLocaleToUi(active)),
            emitCurrent: false);

        return Disposable.Create(() =>
        {
            subscription.Dispose();
            if (Dispatcher.UIThread.CheckAccess())
                app.Resources.MergedDictionaries.Remove(provider);
            else
                Dispatcher.UIThread.Post(() => app.Resources.MergedDictionaries.Remove(provider));
        });
    }

    private static CultureInfo ResolveControlCulture(string localeTag)
    {
        try
        {
            return CultureInfo.GetCultureInfo(localeTag);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo(SupportedLanguages.DefaultFallbackLocale);
        }
    }

    private static async Task DisposeCoreAsync(
        ServiceProvider provider,
        KernelSession kernelSession,
        IDisposable? localeRegistration,
        AppHome home,
        bool ownsHome)
    {
        localeRegistration?.Dispose();
        await kernelSession.DisposeAsync().ConfigureAwait(false);

        var ui = provider.GetRequiredService<IUiDispatcher>();
        if (ui.CheckAccess())
            await provider.DisposeAsync();
        else
            await ui.InvokeAsync(() => provider.DisposeAsync().AsTask());

        if (ownsHome)
            await home.DisposeAsync();
    }
}
