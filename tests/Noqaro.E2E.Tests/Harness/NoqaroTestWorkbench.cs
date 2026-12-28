using Avalonia.Controls;
using System.Collections.Immutable;
using System.Reflection;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Secrets;
using Noqaro.Workbench.Extensibility;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Bootstrap;
using Noqaro.Workbench.Hosting;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Dialogs;

namespace Noqaro.E2E.Tests.Harness;

internal sealed class FakeSecretPrompt : ISecretPromptPort
{
    public Func<SecretInputPromptContext, string?> Handler { get; set; } = _ => "test-secret-value";
    public Func<(string MasterPassword, string AntiPhishingPhrase)?> CreateMasterPasswordHandler { get; set; } =
        () => ("test-master-password", "苍山负雪");
    public Func<VaultUnlockContext, VaultUnlockAttempt?> UnlockAttemptHandler { get; set; } =
        _ => new VaultUnlockAttempt("test-master-password", UsedPin: false);
    public Func<(string CurrentPassword, string NewPassword)?> ChangeMasterPasswordHandler { get; set; } = () => null;
    public Func<bool, (string Pin, bool PersistAcrossRestarts)?> SetPinHandler { get; set; } = _ => null;
    public Func<string, string?> EditPhraseHandler { get; set; } = _ => null;

    public List<SecretInputPromptContext> Requests { get; } = [];
    public int CreateMasterPasswordCount { get; private set; }
    public List<VaultUnlockContext> UnlockRequests { get; } = [];
    public List<VaultUnlockAttemptResult> LastUnlockResults { get; } = [];

    public Task<string?> PromptSecretAsync(SecretInputPromptContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(context);
        return Task.FromResult(Handler(context));
    }

    public Task<(string MasterPassword, string AntiPhishingPhrase)?> PromptCreateMasterPasswordAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CreateMasterPasswordCount++;
        return Task.FromResult(CreateMasterPasswordHandler());
    }

    public async Task<bool> PromptUnlockVaultAsync(
        VaultUnlockContext context,
        Func<VaultUnlockAttempt, CancellationToken, Task<VaultUnlockAttemptResult>> tryUnlock,
        Func<CancellationToken, Task<bool>> resetVault,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        UnlockRequests.Add(context);
        var attempt = UnlockAttemptHandler(context);
        if (attempt is null)
            return false;

        var result = await tryUnlock(attempt, cancellationToken).ConfigureAwait(false);
        LastUnlockResults.Add(result);
        return result.Value is VaultUnlocked;
    }

    public async Task<(string CurrentPassword, string NewPassword)?> PromptChangeMasterPasswordAsync(
        string antiPhishingPhrase,
        Func<string, CancellationToken, Task<bool>> verifyCurrentPassword,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var change = ChangeMasterPasswordHandler();
        if (change is null)
            return null;

        return await verifyCurrentPassword(change.Value.CurrentPassword, cancellationToken).ConfigureAwait(false)
            ? change
            : null;
    }

    public Task<(string Pin, bool PersistAcrossRestarts)?> PromptSetPinAsync(
        string antiPhishingPhrase,
        bool initialPersistAcrossRestarts,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(SetPinHandler(initialPersistAcrossRestarts));
    }

    public Task<string?> PromptEditAntiPhishingPhraseAsync(
        string currentPhrase,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(EditPhraseHandler(currentPhrase));
    }
}

internal sealed class RecordingDialogs : IWorkbenchPrompts
{
    public bool ConfirmResult { get; set; } = true;
    public UnsavedCloseChoice NextUnsavedCloseChoice { get; set; } = UnsavedCloseChoice.Discard;
    public SaveConflictChoice NextSaveConflictChoice { get; set; } = SaveConflictChoice.Overwrite;
    public string? NextPromptText { get; set; }
    public List<string> Messages { get; } = [];
    public List<string> UnsavedClosePrompts { get; } = [];
    public List<(string Title, DocumentExternalStatus Status)> SaveConflictPrompts { get; } = [];

    public Task ShowMessageAsync(string message, string? title = null, MessageKind kind = MessageKind.Information, CancellationToken cancellationToken = default)
    {
        Messages.Add(title ?? message);
        return Task.CompletedTask;
    }

    public Task ShowContentAsync(string title, Control content, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<QuickPickResult<T>> PickAsync<T>(
        IReadOnlyList<Noqaro.Jewel.Controls.QuickPickItem<T>> items,
        Noqaro.Jewel.Controls.QuickPickOptions<T>? options = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<QuickPickResult<T>>(items.FirstOrDefault(static i => i.IsEnabled) is { } first
            ? new QuickPickSelected<T>(first)
            : PickCanceled.Instance);

    public Task<bool> ConfirmAsync(string message, string title, string? confirmText = null, string? cancelText = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConfirmResult);

    public Task<UnsavedCloseChoice> ConfirmUnsavedCloseAsync(string documentTitle)
    {
        UnsavedClosePrompts.Add(documentTitle);
        return Task.FromResult(NextUnsavedCloseChoice);
    }

    public Task<SaveConflictChoice> ConfirmSaveConflictAsync(string documentTitle, DocumentExternalStatus externalStatus)
    {
        SaveConflictPrompts.Add((documentTitle, externalStatus));
        return Task.FromResult(NextSaveConflictChoice);
    }

    public Task<string?> PromptAsync(string title, string? placeholder = null, string? initialValue = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(NextPromptText ?? initialValue);
}

internal sealed class NoqaroTestWorkbench : IAsyncDisposable
{
    private readonly AppHome _home;
    private readonly WorkbenchRuntimeHost _host;
    private readonly bool _ownsSandbox;

    private NoqaroTestWorkbench(
        string sandboxRoot,
        bool ownsSandbox,
        AppHome home,
        WorkbenchRuntimeHost host,
        RecordingDialogs dialogs,
        FakeSecretPrompt secretPrompt)
    {
        SandboxRoot = sandboxRoot;
        _ownsSandbox = ownsSandbox;
        _home = home;
        _host = host;
        Dialogs = dialogs;
        SecretPrompt = secretPrompt;
    }

    public string SandboxRoot { get; }
    public string HomeDir => _home.PhysicalRoot!;
    public MainWindow Window => _host.MainWindow;
    public RecordingDialogs Dialogs { get; }
    public FakeSecretPrompt SecretPrompt { get; }

    public T Get<T>() where T : notnull => _host.Services.GetRequiredService<T>();

    public void RunJobs() => Dispatcher.UIThread.RunJobs();

    public string CreateWorkspaceDir(string name = "workspace")
    {
        var dir = Path.Combine(SandboxRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static async Task<ExtensionInstallResult> InstallPackageAsync(
        string homeDir,
        string packagePath,
        CancellationToken ct = default,
        bool overwrite = false)
    {
        await using var home = new AppHome(homeDir);
        var hostIds = ContributionRegistration.ExtractContributedIds(WorkbenchCompositionRoot.HostContributionAssemblies);
        using var manager = ExtensionManager.CreateOffline(
            home,
            WorkbenchExtension.Assembly,
            hostIds,
            Noqaro.Tests.Common.TestProduct.Default);

        return await manager.InstallPackageAsync(packagePath, overwrite, ct).ConfigureAwait(false);
    }

    public static async Task<ExtensionInstallResult> LinkDirectoryAsync(
        string homeDir,
        string extensionDir,
        CancellationToken ct = default,
        bool overwrite = false)
    {
        await using var home = new AppHome(homeDir);
        var hostIds = ContributionRegistration.ExtractContributedIds(WorkbenchCompositionRoot.HostContributionAssemblies);
        using var manager = ExtensionManager.CreateOffline(
            home,
            WorkbenchExtension.Assembly,
            hostIds,
            Noqaro.Tests.Common.TestProduct.Default);

        return await manager.LinkDirectoryAsync(extensionDir, overwrite, ct).ConfigureAwait(false);
    }

    public static async Task<NoqaroTestWorkbench> StartAsync(
        string? sandboxRoot = null,
        string? homeDir = null,
        bool showWindow = true,
        Action<IServiceCollection>? configureServices = null,
        ImmutableArray<Assembly> bundledExtensions = default,
        CancellationToken ct = default)
    {
        var ownsSandbox = sandboxRoot is null;
        sandboxRoot ??= Path.Combine(Path.GetTempPath(), $"noqaro-e2e-{Guid.NewGuid():N}");
        homeDir ??= Path.Combine(sandboxRoot, "home");

        var dialogs = new RecordingDialogs();
        var secretPrompt = new FakeSecretPrompt();
        var home = new AppHome(homeDir);

        var launchOptions = new WorkbenchLaunchOptions
        {
            Product = Noqaro.Tests.Common.TestProduct.Default,
            BundledExtensions = bundledExtensions.IsDefault ? [] : bundledExtensions,
            ConfigureServices = services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IWorkbenchPrompts>(_ => dialogs));
                services.Replace(ServiceDescriptor.Singleton<IDialogs>(_ => dialogs));
                services.Replace(ServiceDescriptor.Singleton<ISecretPromptPort>(secretPrompt));
                services.Replace(ServiceDescriptor.Singleton<IUriProtocolRegistrar>(NoopUriProtocolRegistrar.Instance));
                configureServices?.Invoke(services);
            }
        };

        var host = await WorkbenchRuntimeHost.StartAsync(
            home,
            ownsHome: false,
            launchOptions,
            cancellationToken: ct);

        if (showWindow)
        {
            host.MainWindow.Show();
            Dispatcher.UIThread.RunJobs();
        }

        return new NoqaroTestWorkbench(sandboxRoot, ownsSandbox, home, host, dialogs, secretPrompt);
    }

    public static async Task WaitUntilAsync(Func<Task<bool>> predicate, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!await predicate())
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("E2E condition timed out.");

            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25, ct);
        }
        Dispatcher.UIThread.RunJobs();
    }

    public static async Task WaitUntilAsync(Func<bool> predicate, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("E2E condition timed out.");

            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25, ct);
        }
        Dispatcher.UIThread.RunJobs();
    }

    public async Task CloseWindowAsync(CancellationToken ct = default)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Window.Closed += (_, _) => closed.TrySetResult();
        Window.Close();
        while (!closed.Task.IsCompleted)
        {
            ct.ThrowIfCancellationRequested();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15, ct);
        }
        Dispatcher.UIThread.RunJobs();
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _home.DisposeAsync();
        if (_ownsSandbox && Directory.Exists(SandboxRoot))
        {
            try { Directory.Delete(SandboxRoot, recursive: true); } catch { }
        }
    }
}
