using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.Extensibility;
using Noqaro.Jewel.Fonts;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Platform.Activation;

namespace Noqaro.Workbench.Bootstrap;

public sealed record WorkbenchLaunchOptions
{
    public required ProductIdentity Product { get; init; }
    public string? HomePath { get; init; }
    public Func<WindowIcon?>? WindowIconFactory { get; init; }
    public Func<string>? LicenseTextProvider { get; init; }
    public Func<string>? NoticesTextProvider { get; init; }
    public Assembly? VersionSourceAssembly { get; init; }
    public ImmutableArray<Assembly> BundledExtensions { get; init; } = [];
    public Action<IServiceCollection>? ConfigureServices { get; init; }
}

public static class WorkbenchLauncher
{
    private const int MaxPrimaryAcquireAttempts = 6;
    private static readonly TimeSpan PrimaryContentionRetryDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Runs the desktop application, forwarding activation targets if another instance is already running.
    /// </summary>
    public static int Run(string[] args, WorkbenchLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var product = options.Product ?? throw new ArgumentException("Product identity is required.", nameof(options));
        var launchArgs = LaunchArgs.Parse(args);
        var homePath = ResolveHomePath(options, launchArgs.HomePath);

        SingleInstanceActivationBridge? primaryBridge = null;
        for (var attempt = 0; attempt < MaxPrimaryAcquireAttempts; attempt++)
        {
            var singleInstance = SingleInstanceActivationBridge
                .TryAcquireOrForwardAsync(homePath, product, launchArgs.Targets)
                .GetAwaiter()
                .GetResult();

            switch (singleInstance)
            {
                case ForwardedToPrimary:
                    return 0;

                case PrimaryAcquired(var acquired):
                    primaryBridge = acquired;
                    goto Acquired;

                case PrimaryContended:
                    if (attempt + 1 < MaxPrimaryAcquireAttempts)
                        Thread.Sleep(PrimaryContentionRetryDelay);
                    break;
            }
        }

    Acquired:
        var startup = new WorkbenchStartup(options, homePath, launchArgs, primaryBridge);
        int exitCode;
        try
        {
            exitCode = BuildAvaloniaApp(startup).StartWithClassicDesktopLifetime([]);
        }
        catch (Exception ex)
        {
            WriteCrashLog(homePath, ex);
            throw;
        }
        finally
        {
            primaryBridge?.Dispose();
        }

        return startup.ResolveExit(exitCode) switch
        {
            RestartExit(var restartArgs) => SpawnRestartAndExit(restartArgs),
            NormalExit(var code) => code,
            null => exitCode
        };
    }

    public static AppBuilder BuildAvaloniaApp(WorkbenchLaunchOptions? options = null) =>
        options is null
            ? BuildAvaloniaApp((WorkbenchStartup?)null)
            : BuildAvaloniaApp(new WorkbenchStartup(options, ResolveHomePath(options, cliHomePath: null)));

    private static string ResolveHomePath(WorkbenchLaunchOptions options, string? cliHomePath)
    {
        if (!string.IsNullOrWhiteSpace(cliHomePath))
            return Path.GetFullPath(cliHomePath);

        return string.IsNullOrWhiteSpace(options.HomePath)
            ? AppHome.ResolveRootPath(options.Product)
            : Path.GetFullPath(options.HomePath);
    }

    private static int SpawnRestartAndExit(ImmutableArray<string> restartArgs)
    {
        if (Environment.ProcessPath is { Length: > 0 } processPath)
        {
            var startInfo = new ProcessStartInfo(processPath) { UseShellExecute = false };
            foreach (var arg in restartArgs)
                startInfo.ArgumentList.Add(arg);
            Process.Start(startInfo);
        }

        return 0;
    }

    private static void WriteCrashLog(string homePath, Exception exception)
    {
        try
        {
            string logsDir = Path.Combine(homePath, "logs");
            Directory.CreateDirectory(logsDir);
            string crashPath = Path.Combine(logsDir, "crash.log");
            string entry = $"[{DateTimeOffset.Now:O}] Fatal unhandled exception:{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(crashPath, entry);
        }
        catch
        {
            // Never mask the original fatal exception.
        }
    }

    private static AppBuilder BuildAvaloniaApp(WorkbenchStartup? startup) =>
        AppBuilder.Configure(() => startup is null ? new App() : new App(startup))
            .UsePlatformDetect()
            .WithJewelFonts()
            .LogToTrace();
}
