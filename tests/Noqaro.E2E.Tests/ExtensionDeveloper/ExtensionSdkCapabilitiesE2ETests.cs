using Avalonia.Headless.XUnit;
using Noqaro.Workbench.Workspace;
using Noqaro.Workbench.Extensibility;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.Workspace;
using Noqaro.Workbench.Shell;
using Xunit;
using Zio;

namespace Noqaro.E2E.Tests.ExtensionDeveloper;

public sealed class ExtensionSdkCapabilitiesE2ETests : IDisposable
{
    private readonly string _sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-sdk-e2e-{Guid.NewGuid():N}");

    [AvaloniaFact]
    public async Task Extension_CanUse_ZioStorage_CustomFileSystem_ViewTab_SecretsWithVerification_AndToast()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildDir = Path.Combine(_sandboxRoot, "build-fullsdk");

        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Avalonia.Controls;
            using CommunityToolkit.Mvvm.Input;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Noqaro.Extensibility;
            using Zio;
            using Zio.FileSystems;

            namespace Acme.FullSdk;

            [Extension("acme.fullsdk", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "support@acme.example")]
            public sealed class FullSdkExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.Services.AddHostedService<BootHostedService>();
                    builder
                        .AddFileSystem(
                            "acme",
                            new() { DisplayName = L10n.FsAcme },
                            static async (_, ct) =>
                            {
                                var fs = new MemoryFileSystemAsync();
                                await fs.WriteAllTextAsync("/hello.txt", "hello from acme://", ct);
                                return fs;
                            })
                        .AddViewTab<AcmeDashboardViewModel, AcmeDashboardView>(
                            "dashboard",
                            new() { Title = L10n.TabDashboard },
                            commands => commands.Add("refresh-dashboard", static vm => vm.RefreshDashboardCommand, new()
                            {
                                Title = L10n.TabDashboard,
                                KeyBindings = ["F5"]
                            }));

                    builder.Commands.Add<FullSdkCommands>(commands =>
                    {
                        commands
                            .Add("secret-roundtrip", static c => c.SecretRoundtripCommand, new() { Title = L10n.ExtName })
                            .Add("open-help", static c => c.OpenHelpCommand, new() { Title = L10n.ExtName })
                            .Add("probe-ws-storage", static c => c.ProbeWorkspaceStorageCommand, new() { Title = L10n.ExtName });
                    });
                }
            }

            public sealed class BootHostedService(IExtensionInfo info, IExtensionStorage directStorage) : IHostedService
            {
                public async Task StartAsync(CancellationToken cancellationToken)
                {
                    if (!ReferenceEquals(info.Storage, directStorage) ||
                        info.InstallUri is not { IsInitialized: true } installUri ||
                        !info.Storage.DataUri.IsInitialized ||
                        !info.Storage.CacheUri.IsInitialized)
                    {
                        throw new InvalidOperationException("Extension storage or InstallUri contract violated.");
                    }

                    await info.Storage.Data.WriteAllTextAsync("/boot.txt", $"booted:{info.Id.Value}", cancellationToken);
                    await info.Storage.Data.WriteAllTextAsync("/paths.txt", $"{installUri.Path.FullName}|{info.Storage.DataUri.Path.FullName}|{info.Storage.CacheUri.Path.FullName}", cancellationToken);
                }

                public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            }

            public sealed partial class AcmeDashboardViewModel(IExtensionInfo info) : IViewTab
            {
                private int _refreshes;

                [RelayCommand]
                private async Task RefreshDashboardAsync()
                {
                    _refreshes++;
                    await info.Storage.Data.WriteAllTextAsync("/dashboard-refresh.txt", $"refreshed:{_refreshes}");
                }

                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }
            public sealed class AcmeDashboardView : TextBlock
            {
                public AcmeDashboardView() => Text = "Acme Dashboard Content";
            }

            public static class FullSdkSecrets
            {
                public static readonly SecretKey ApiToken = new("api-token");
            }

            public sealed partial class FullSdkCommands(
                ISecrets secrets,
                IExtensionInfo info,
                INotifications notifications,
                IKnowledgeBase knowledgeBase,
                IWorkspace workspace)
            {
                [RelayCommand]
                private async Task SecretRoundtripAsync(CancellationToken ct)
                {
                    var prompt = await secrets.PromptAndStoreAsync(
                        FullSdkSecrets.ApiToken,
                        new SecretPromptRequest { Title = "Acme API Token", Description = "Enter Acme API Token" },
                        new SecretOptions { DisplayName = "Acme API Token" },
                        cancellationToken: ct);

                    if (prompt.Value is not SecretStored)
                    {
                        await info.Storage.Data.WriteAllTextAsync("/secret-result.txt", "canceled", ct);
                        return;
                    }

                    var read1 = await secrets.GetAsync(FullSdkSecrets.ApiToken, SecretAccessMode.Interactive, ct);
                    var read2 = await secrets.GetAsync(FullSdkSecrets.ApiToken, SecretAccessMode.Silent, ct);
                    var value = read1.Value is SecretValue f1 && read2.Value is SecretValue f2 && f1.Plaintext == f2.Plaintext
                        ? f1.Plaintext
                        : "missing";

                    notifications.Post("Acme Secret", $"Stored {value.Length} chars", NotificationSeverity.Success);
                    await info.Storage.Data.WriteAllTextAsync("/secret-result.txt", value, ct);
                }

                [RelayCommand]
                private async Task OpenHelpAsync()
                {
                    var result = await knowledgeBase.OpenAsync(new KnowledgeTopicId(info.Id, "guide"));
                    await info.Storage.Data.WriteAllTextAsync("/kb-result.txt", result.Value is KnowledgeOpened opened ? opened.TopicId.Value : "failed");
                }

                [RelayCommand]
                private async Task ProbeWorkspaceStorageAsync()
                {
                    if (workspace.State.CurrentValue.Value is OpenWorkspace open)
                    {
                        await open.Storage.Data.WriteAllTextAsync("/ws-state.txt", $"{open.Id}:{open.Storage.DataUri.Path.FullName}:{open.Storage.CacheUri.Path.FullName}");
                        await open.Storage.Cache.WriteAllTextAsync("/ws-cache.tmp", "cached");
                    }
                }
            }
            """;

        var compiled = await ExtensionTestCompiler.CompileAsync(
            "Acme.FullSdk",
            source,
            buildDir,
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = """
                    ext-name = Acme Full SDK
                    fs-acme = Acme Memory FS
                    tab-dashboard = Acme Dashboard
                    secret-api-token = API Token
                    """,
                ["Knowledge/en-US/guide.md"] = """
                    ---
                    title: Acme Help Guide
                    ---
                    # Acme Help Guide

                    Welcome to Acme extension docs.
                    """
            },
            ct: ct);
        Assert.True(compiled.Succeeded, string.Join(Environment.NewLine, compiled.CompilationDiagnostics));

        var homeDir = Path.Combine(_sandboxRoot, "home");
        var installed = await NoqaroTestWorkbench.InstallPackageAsync(homeDir, compiled.PackagePath!, ct);
        Assert.IsType<ExtensionStaged>(installed.Value);

        await using var wb = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, ct: ct);
        wb.SecretPrompt.Handler = _ => "tok_live_12345";

        // 1. Zio IExtensionInfo.Storage.Data wrote to NOQARO_HOME/data/extensions/acme.fullsdk/boot.txt
        var bootFile = Path.Combine(homeDir, "data", "extensions", "acme.fullsdk", "boot.txt");
        Assert.True(File.Exists(bootFile));
        Assert.Equal("booted:acme.fullsdk", await File.ReadAllTextAsync(bootFile, ct));

        // 2. Custom Zio [FileSystem("acme")] mounts in Workspace & FileExplorer discovers /hello.txt
        var wsService = wb.Get<WorkspaceService>();
        var acmeWs = await wsService.CreateWorkspaceAsync("AcmeTest", activate: true, ct);
        await wsService.MountUriAsync(new ResourceUri(new ResourceScheme("acme"), UPath.Root), ct: ct);
        var explorer = wb.Get<FileExplorerViewModel>();
        await NoqaroTestWorkbench.WaitUntilAsync(
            () => explorer.Roots.Count == 1 && explorer.Roots[0].Children.Any(c => c.Name == "hello.txt"),
            ct);

        // Verify eager per-workspace storage across Data & Cache zones + InstallPath / DataPath / CachePath
        var pathsRecord = (await File.ReadAllTextAsync(Path.Combine(homeDir, "data", "extensions", "acme.fullsdk", "paths.txt"), ct)).Split('|');
        Assert.Equal(3, pathsRecord.Length);
        Assert.Contains("/extensions/store/acme.fullsdk/", pathsRecord[0], StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("/data/extensions/acme.fullsdk", pathsRecord[1], StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("/cache/extensions/acme.fullsdk", pathsRecord[2], StringComparison.OrdinalIgnoreCase);

        var wsExtDataDir = Path.Combine(homeDir, "data", "workspaces", acmeWs.Id.Value.ToString("D"), "acme.fullsdk");
        var wsExtCacheDir = Path.Combine(homeDir, "cache", "workspaces", acmeWs.Id.Value.ToString("D"), "acme.fullsdk");
        Assert.True(Directory.Exists(wsExtDataDir));
        Assert.True(Directory.Exists(wsExtCacheDir));

        var probeRes = await wb.Get<Workbench.Commands.CommandService>().ExecuteAsync(
            new CommandId("acme.fullsdk/probe-ws-storage"),
            ct);
        Assert.IsType<CommandSucceeded>(probeRes.Value);
        var wsStateFile = Path.Combine(wsExtDataDir, "ws-state.txt");
        var wsCacheFile = Path.Combine(wsExtCacheDir, "ws-cache.tmp");
        Assert.True(File.Exists(wsStateFile));
        Assert.True(File.Exists(wsCacheFile));
        Assert.Contains(acmeWs.Id.Value.ToString("D"), await File.ReadAllTextAsync(wsStateFile, ct), StringComparison.OrdinalIgnoreCase);

        // 3. [ViewTab] opens cleanly via IViewTabs without file toolbar and without polluting Explorer's OpenDocuments,
        //    and its scoped command activates only while the ViewTab is active.
        var commandSvc = wb.Get<Workbench.Commands.CommandService>();
        var dashRefreshCmd = new CommandId("acme.fullsdk/refresh-dashboard");
        Assert.False(commandSvc.CanExecute(dashRefreshCmd));

        var viewTabs = wb.Get<IViewTabs>();
        var dashId = new ViewTabId("acme.fullsdk/dashboard");
        Assert.False(viewTabs.ObserveOpen(dashId).CurrentValue);
        await viewTabs.OpenAsync(dashId);
        wb.RunJobs();
        Assert.True(viewTabs.ObserveOpen(dashId).CurrentValue);
        Assert.True(commandSvc.CanExecute(dashRefreshCmd));
        Assert.IsType<CommandSucceeded>((await commandSvc.ExecuteAsync(dashRefreshCmd, ct)).Value);
        Assert.Equal("refreshed:1", await File.ReadAllTextAsync(Path.Combine(homeDir, "data", "extensions", "acme.fullsdk", "dashboard-refresh.txt"), ct));

        var mainVm = wb.Get<MainViewModel>();
        var tab = Assert.Single(mainVm.Documents);
        Assert.IsType<ViewTabItem>(tab);
        Assert.Empty(explorer.OpenDocuments);
        Assert.False(mainVm.StatusBar.ShowFileStatus);

        // 4. ISecrets (Master Password vault + blinded per-extension isolation) + non-blocking Toast
        var cmdRes = await wb.Get<Workbench.Commands.CommandService>().ExecuteAsync(
            new CommandId("acme.fullsdk/secret-roundtrip"),
            ct);
        Assert.IsType<CommandSucceeded>(cmdRes.Value);
        var secretResultPath = Path.Combine(homeDir, "data", "extensions", "acme.fullsdk", "secret-result.txt");
        Assert.Equal("tok_live_12345", await File.ReadAllTextAsync(secretResultPath, ct));
        Assert.Equal(1, wb.SecretPrompt.CreateMasterPasswordCount);
        Assert.Single(wb.SecretPrompt.Requests);

        // Blind vault files must not leak extension ID, secret key, or plaintext value on disk
        var dataVaultDir = Path.Combine(homeDir, "data", ".vault");
        var stateVaultDir = Path.Combine(homeDir, "state", ".vault");
        var vaultFiles = Directory.GetFiles(dataVaultDir, "*", SearchOption.AllDirectories)
            .Concat(Directory.Exists(stateVaultDir) ? Directory.GetFiles(stateVaultDir, "*", SearchOption.AllDirectories) : []);
        foreach (var file in vaultFiles)
        {
            var raw = await File.ReadAllBytesAsync(file, ct);
            var text = System.Text.Encoding.UTF8.GetString(raw);
            Assert.DoesNotContain("acme.fullsdk", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("api-token", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("tok_live_12345", text, StringComparison.Ordinal);
        }

        wb.RunJobs();
        var toast = Assert.Single(mainVm.Notifications.FloatingItems);
        Assert.Equal("Acme Secret", toast.Title);
        Assert.Equal(Jewel.Controls.BannerSeverity.Success, toast.Severity);
        Assert.Equal("Acme Full SDK", toast.Source);

        // 5. Plugin-contributed Knowledge Base topic + IKnowledgeBase injection
        var kbCmdRes = await wb.Get<Workbench.Commands.CommandService>().ExecuteAsync(
            new CommandId("acme.fullsdk/open-help"),
            ct);
        Assert.IsType<CommandSucceeded>(kbCmdRes.Value);
        Assert.Equal("acme.fullsdk/guide", await File.ReadAllTextAsync(Path.Combine(homeDir, "data", "extensions", "acme.fullsdk", "kb-result.txt"), ct));

        // 6. Archiving and permanently deleting workspace purges extension workspace storage in both Data and Cache zones
        Assert.False(await wsService.DeleteWorkspaceAsync(acmeWs.Id, ct));
        Assert.True(await wsService.ArchiveWorkspaceAsync(acmeWs.Id, ct));
        Assert.True(await wsService.DeleteWorkspaceAsync(acmeWs.Id, ct));
        Assert.False(Directory.Exists(Path.Combine(homeDir, "data", "workspaces", acmeWs.Id.Value.ToString("D"))));
        Assert.False(Directory.Exists(Path.Combine(homeDir, "cache", "workspaces", acmeWs.Id.Value.ToString("D"))));
        Assert.True(File.Exists(bootFile));
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            try { Directory.Delete(_sandboxRoot, recursive: true); } catch { }
        }
    }
}
