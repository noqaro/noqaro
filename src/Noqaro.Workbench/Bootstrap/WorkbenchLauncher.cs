using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Jewel.Fonts;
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
    /// <summary>
    /// Runs the desktop application, forwarding activation arguments if another instance is already running.
    /// </summary>
    public static int Run(string[] args, WorkbenchLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var product = options.Product ?? throw new ArgumentException("Product identity is required.", nameof(options));
        var homePath = ResolveHomePath(options);
        var initialPayload = ExtractInitialActivationPayload(args);

        SingleInstanceActivationBridge? primaryBridge = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (acquired, forwarded) = SingleInstanceActivationBridge
                .TryAcquirePrimaryOrForwardAsync(homePath, product, initialPayload)
                .GetAwaiter()
                .GetResult();

            if (forwarded)
                return 0;

            if (acquired is not null)
            {
                primaryBridge = acquired;
                break;
            }
        }

        var startupOptions = new WorkbenchStartupOptions(options, homePath, primaryBridge, initialPayload);
        int exitCode;
        try
        {
            exitCode = BuildAvaloniaApp(startupOptions).StartWithClassicDesktopLifetime(args);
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

        if (startupOptions.IsRestartApproved && Environment.ProcessPath is { Length: > 0 } processPath)
        {
            var startInfo = new ProcessStartInfo(processPath) { UseShellExecute = false };
            foreach (var arg in args)
                startInfo.ArgumentList.Add(arg);
            Process.Start(startInfo);
        }

        return exitCode;
    }

    public static AppBuilder BuildAvaloniaApp(WorkbenchLaunchOptions? options = null) =>
        options is null
            ? BuildAvaloniaApp((WorkbenchStartupOptions?)null)
            : BuildAvaloniaApp(new WorkbenchStartupOptions(options, ResolveHomePath(options)));

    internal static string? ExtractInitialActivationPayload(string[]? args)
    {
        if (args is null || args.Length == 0)
            return null;

        foreach (var arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg) || arg.StartsWith("--", StringComparison.Ordinal))
                continue;

            return arg.Trim();
        }

        return null;
    }

    private static string ResolveHomePath(WorkbenchLaunchOptions options) =>
        string.IsNullOrWhiteSpace(options.HomePath)
            ? AppHome.ResolveRootPath(options.Product)
            : Path.GetFullPath(options.HomePath);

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

    private static AppBuilder BuildAvaloniaApp(WorkbenchStartupOptions? options) =>
        AppBuilder.Configure(() => options is null ? new App() : new App(options))
            .UsePlatformDetect()
            .WithJewelFonts()
            .LogToTrace();
}
