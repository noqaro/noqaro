using Avalonia.Headless.XUnit;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Samples.HelloWorkbench;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Extensions;
using Noqaro.Workbench.Notifications;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Windowing;
using Noqaro.Workbench.Chrome;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class BundledExtensionE2ETests : IDisposable
{
    private readonly string _sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-bundled-{Guid.NewGuid():N}");

    [AvaloniaFact]
    public async Task BundledExtension_RunsFullLifecycle_IsolatesStorageAndLocales_AndSupportsDisableAcrossRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home");
        var bundledId = new ExtensionId("samples.hello-workbench");
        var bundledAssembly = typeof(HelloWorkbenchExtension).Assembly;

        await using (var wb = await NoqaroTestWorkbench.StartAsync(
            _sandboxRoot,
            homeDir,
            showWindow: false,
            bundledExtensions: [bundledAssembly],
            ct: ct))
        {
            // 1. ActivateAsync ran and wrote into isolated extension storage
            Assert.True(File.Exists(Path.Combine(homeDir, "data", "extensions", bundledId.Value, "activation.log")));

            // 2. Visible in Extensions ViewTab as Active, Bundled, toggleable, non-uninstallable
            await wb.Get<IViewTabs>().OpenAsync(KnownWorkbenchIds.ViewTabs.Extensions);
            wb.RunJobs();
            var extTab = Assert.Single(wb.Get<MainViewModel>().Documents.OfType<ViewTabItem>(), d => d.Id == KnownWorkbenchIds.ViewTabs.Extensions);
            var extVm = Assert.IsType<ExtensionsViewModel>(extTab.ViewModel);
            var item = Assert.Single(extVm.Items, i => i.Id == bundledId);
            Assert.True(item.IsBundled);
            Assert.False(item.CanUninstall);
            Assert.True(item.CanToggle);
            Assert.False(item.HasError);
            Assert.Equal(ExtensionRowBadgeKind.None, item.RowBadgeKind);
            Assert.NotEqual("ext-name", item.DisplayName);

            // 3. Contributed command runs via extension-scoped DI container and posts a localized notification
            var notifications = wb.Get<NotificationService>();
            var cmdTask = wb.Get<CommandService>().ExecuteAsync(new CommandId("samples.hello-workbench/greet"), ct);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (notifications.Current.Floating.IsEmpty && DateTime.UtcNow < deadline)
                await Task.Delay(20, ct);

            var toast = Assert.Single(notifications.Current.Floating);
            notifications.Dismiss(toast.Id);

            var cmdResult = await cmdTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.IsType<CommandSucceeded>(cmdResult.Value);
            Assert.True(File.Exists(Path.Combine(homeDir, "data", "extensions", bundledId.Value, "greet-count.txt")));

            // 4. Uninstall is cleanly rejected for bundled extensions
            var manager = wb.Get<ExtensionManager>();
            var uninstall = await manager.UninstallAsync(bundledId, cancellationToken: ct);
            Assert.IsType<ExtensionUninstallRejected>(uninstall.Value);

            // 5. Disabling an active bundled extension keeps RuntimeActive in session and marks RequiresRestart
            var disabled = await manager.SetEnabledAsync(bundledId, enabled: false, cancellationToken: ct);
            var toggled = Assert.IsType<ExtensionToggled>(disabled.Value);
            Assert.False(toggled.IsEnabled);
            var recordAfterDisable = manager.TryGetRecord(bundledId);
            Assert.NotNull(recordAfterDisable);
            Assert.IsType<RuntimeActive>(recordAfterDisable.RuntimeState.Value);
            Assert.True(recordAfterDisable.BootEnabled);
            Assert.False(recordAfterDisable.IsEnabled);
            Assert.True(recordAfterDisable.RequiresRestart);

            // Re-enabling before restart clears RequiresRestart
            var reenabled = await manager.SetEnabledAsync(bundledId, enabled: true, cancellationToken: ct);
            var reenabledToggle = Assert.IsType<ExtensionToggled>(reenabled.Value);
            Assert.True(reenabledToggle.IsEnabled);
            var recordAfterReenable = manager.TryGetRecord(bundledId);
            Assert.NotNull(recordAfterReenable);
            Assert.False(recordAfterReenable.RequiresRestart);

            // Disable again before closing so we verify disabled state persists across restarts
            Assert.IsType<ExtensionToggled>((await manager.SetEnabledAsync(bundledId, enabled: false, cancellationToken: ct)).Value);
        }

        // 6. On restart, the disabled bundled extension stays disabled and is not activated
        File.Delete(Path.Combine(homeDir, "data", "extensions", bundledId.Value, "activation.log"));

        await using (var wb2 = await NoqaroTestWorkbench.StartAsync(
            _sandboxRoot,
            homeDir,
            showWindow: false,
            bundledExtensions: [bundledAssembly],
            ct: ct))
        {
            Assert.False(File.Exists(Path.Combine(homeDir, "data", "extensions", bundledId.Value, "activation.log")));
            var record = Assert.Single(wb2.Get<ExtensionManager>().Current.OrderedRecords, r => r.Id == bundledId);
            Assert.False(record.IsEnabled);
            Assert.False(record.BootEnabled);
            Assert.False(record.RequiresRestart);
            Assert.IsType<RuntimeInactive>(record.RuntimeState.Value);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            try { Directory.Delete(_sandboxRoot, recursive: true); }
            catch { }
        }
    }
}
