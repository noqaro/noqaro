using System.Security.Cryptography;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Secrets;
using Noqaro.Workbench.Settings;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Platform;
using R3;
using Noqaro.Workbench.Platform.Activation;
using Noqaro.Workbench.Platform.Windows.Activation;
using Noqaro.Extensibility;
using Xunit;

namespace Noqaro.E2E.Tests.Platform;

public sealed class PlatformInteropE2ETests : IDisposable
{
    private readonly string _sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-platform-{Guid.NewGuid():N}");

    [Fact]
    public void AddNoqaroPlatform_RegistersPlatformServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Noqaro.Tests.Common.TestProduct.Default);
        services.AddSingleton(_ => new AppHome(Path.Combine(_sandboxRoot, "platform-home")));
        services.AddNoqaroPlatform();
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IUriProtocolRegistrar>());
        Assert.NotNull(provider.GetRequiredService<IShellContextMenuRegistrar>());
        Assert.NotNull(provider.GetRequiredService<TerminalLauncher>());
    }

    [AvaloniaFact]
    public async Task EnvelopeSecretVault_SupportsMasterPasswordLifecycle_PinRevocation_AndReset()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "vault-home");

        await using var wb = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: false, ct: ct);

        var masterPassword = "initial-strong-master-password";
        wb.SecretPrompt.CreateMasterPasswordHandler = () => (masterPassword, "苍山负雪");
        wb.SecretPrompt.UnlockAttemptHandler = _ => new VaultUnlockAttempt(masterPassword, UsedPin: false);

        var vault = wb.Get<EnvelopeSecretVault>();
        var extId = new ExtensionId("acme.vault");
        var key1 = new SecretKey("token");
        var key2 = new SecretKey("second-token");

        Assert.Equal(SecretVaultState.Uninitialized, vault.State.CurrentValue);

        // First write initializes the vault by prompting once for Master Password
        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(extId, key1, "secret-alpha", new SecretOptions { DisplayName = "Alpha" }, ct)).Value);
        Assert.Equal(1, wb.SecretPrompt.CreateMasterPasswordCount);
        Assert.Equal(SecretVaultState.Unlocked, vault.State.CurrentValue);

        // Subsequent writes while unlocked do not re-prompt
        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(extId, key2, "secret-beta", null, ct)).Value);
        Assert.Equal(1, wb.SecretPrompt.CreateMasterPasswordCount);

        // Enable session PIN and lock
        Assert.True(await vault.SetPinAsync("246810", persistAcrossRestarts: false, ct));
        Assert.True(vault.IsPinConfigured);

        vault.Lock();
        Assert.Equal(SecretVaultState.Locked, vault.State.CurrentValue);

        // Silent read while locked returns SecretVaultLocked without prompting
        var silentLocked = await vault.GetForExtensionAsync(extId, key1, SecretAccessMode.Silent, ct);
        Assert.IsType<SecretVaultLocked>(silentLocked.Value);
        Assert.Empty(wb.SecretPrompt.UnlockRequests);

        // 5 consecutive wrong PIN attempts revoke PIN and fall back to Master Password
        wb.SecretPrompt.UnlockAttemptHandler = _ => new VaultUnlockAttempt("000000", UsedPin: true);
        for (var i = 0; i < VaultFormatSpec.MaxPinFailedAttempts; i++)
        {
            var attempt = await vault.GetForExtensionAsync(extId, key1, SecretAccessMode.Interactive, ct);
            Assert.IsType<SecretVaultLocked>(attempt.Value);
        }

        Assert.False(vault.IsPinConfigured);
        Assert.IsType<VaultPinRevoked>(wb.SecretPrompt.LastUnlockResults[^1].Value);

        // Master Password still unlocks and preserves all stored secrets
        wb.SecretPrompt.UnlockAttemptHandler = _ => new VaultUnlockAttempt(masterPassword, UsedPin: false);
        var unlockedRead = await vault.GetForExtensionAsync(extId, key1, SecretAccessMode.Interactive, ct);
        Assert.Equal("secret-alpha", Assert.IsType<SecretValue>(unlockedRead.Value).Plaintext);

        // O(1) Master Password rotation preserves existing secrets
        Assert.True(await vault.ChangeMasterPasswordAsync(masterPassword, "rotated-master-password", ct));

        vault.Lock();
        wb.SecretPrompt.UnlockAttemptHandler = _ => new VaultUnlockAttempt("rotated-master-password", UsedPin: false);
        var readAfterRotate = await vault.GetForExtensionAsync(extId, key2, SecretAccessMode.Interactive, ct);
        Assert.Equal("secret-beta", Assert.IsType<SecretValue>(readAfterRotate.Value).Plaintext);

        // Reset deletes vault files and returns to Uninitialized
        await vault.ResetVaultAsync(ct);
        Assert.Equal(SecretVaultState.Uninitialized, vault.State.CurrentValue);
        var afterReset = await vault.ListAsync(extId, SecretAccessMode.Silent, ct);
        Assert.Empty(Assert.IsType<SecretsListed>(afterReset.Value).Items);
    }

    [Fact]
    public async Task SingleInstanceActivationBridge_AcquiresPrimary_AndForwardsFocusAndMultiTargetMessages()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home");

        var primaryResult = await SingleInstanceActivationBridge.TryAcquireOrForwardAsync(
            homeDir,
            Noqaro.Tests.Common.TestProduct.Default,
            cancellationToken: ct);
        var primary = Assert.IsType<PrimaryAcquired>(primaryResult.Value).Bridge;

        await using (primary)
        {
            var received = new List<ActivationMessage>();
            var twoMessagesArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var sub = primary.Activations.Subscribe(msg =>
            {
                lock (received)
                {
                    received.Add(msg);
                    if (received.Count == 2)
                        twoMessagesArrived.TrySetResult();
                }
            });

            var focusForward = await SingleInstanceActivationBridge.TryAcquireOrForwardAsync(
                homeDir,
                Noqaro.Tests.Common.TestProduct.Default,
                targets: [],
                cancellationToken: ct);
            Assert.IsType<ForwardedToPrimary>(focusForward.Value);

            System.Collections.Immutable.ImmutableArray<string> expectedTargets =
            [
                "noqaro://extensions/install?uri=file:/mnt/c/pkg/hello.noqaro-ext",
                "C:\\workspace\\notes.txt"
            ];
            var targetsForward = await SingleInstanceActivationBridge.TryAcquireOrForwardAsync(
                homeDir,
                Noqaro.Tests.Common.TestProduct.Default,
                expectedTargets,
                cancellationToken: ct);
            Assert.IsType<ForwardedToPrimary>(targetsForward.Value);

            await twoMessagesArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            Assert.Same(ActivationMessage.FocusWindow.Instance, received[0]);
            var openTargets = Assert.IsType<ActivationMessage.OpenTargets>(received[1]);
            Assert.Equal(expectedTargets, openTargets.Targets);
        }
    }

    [Fact]
    public void WindowsUriProtocolRegistrar_RegistersQueriesAndUnregisters_IsolatedHkcuSubKey()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var testRoot = $@"Software\NoqaroTests\{Guid.NewGuid():N}";
        var classesSubKey = $@"{testRoot}\Classes";
        var registrar = new WindowsUriProtocolRegistrar("\"C:\\Fake\\Noqaro.exe\" \"%1\"", Noqaro.Tests.Common.TestProduct.Default, classesSubKey);

        try
        {
            var before = registrar.GetStatus();
            Assert.True(before.IsSupported);
            Assert.False(before.IsRegistered);

            Assert.IsType<ProtocolRegistered>(registrar.Register().Value);

            var after = registrar.GetStatus();
            Assert.True(after.IsSupported);
            Assert.True(after.IsRegistered);

            Assert.IsType<ProtocolUnregistered>(registrar.Unregister().Value);

            var afterUnregister = registrar.GetStatus();
            Assert.False(afterUnregister.IsRegistered);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void WindowsShellContextMenuRegistrar_RegistersDetectsOutdatedPathAndUnregisters_IsolatedHkcuSubKey()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var testRoot = $@"Software\NoqaroTests\{Guid.NewGuid():N}";
        var classesSubKey = $@"{testRoot}\Classes";
        var fileCmd = "\"C:\\Fake\\Noqaro.exe\" \"%1\"";
        Assert.Equal("\"C:\\Fake\\Noqaro.exe\",0", ShellContextMenuRegistration.ResolveIconSpec(fileCmd));

        var registrar = new WindowsShellContextMenuRegistrar(
            Noqaro.Tests.Common.TestProduct.Default,
            fileCmd,
            "\"C:\\Fake\\Noqaro.exe\",0",
            classesSubKey);

        try
        {
            var before = registrar.GetStatus();
            Assert.True(before.IsSupported);
            Assert.False(before.IsFileRegistered);
            Assert.False(before.HasOutdatedPath);

            Assert.IsType<ShellContextMenuUpdated>(registrar.SetFileMenu(true, "Open with Noqaro").Value);
            var afterFile = registrar.GetStatus();
            Assert.True(afterFile.IsFileRegistered);
            Assert.False(afterFile.HasOutdatedPath);

            // Simulate executable moving to a new path -> HasOutdatedPath becomes true
            var movedRegistrar = new WindowsShellContextMenuRegistrar(
                Noqaro.Tests.Common.TestProduct.Default,
                "\"D:\\Moved\\Noqaro.exe\" \"%1\"",
                "\"D:\\Moved\\Noqaro.exe\",0",
                classesSubKey);
            var movedStatus = movedRegistrar.GetStatus();
            Assert.True(movedStatus.IsFileRegistered);
            Assert.True(movedStatus.HasOutdatedPath);

            // Unregister cleanly
            Assert.IsType<ShellContextMenuUpdated>(movedRegistrar.SetFileMenu(false, "Open with Noqaro").Value);
            var afterRemove = movedRegistrar.GetStatus();
            Assert.False(afterRemove.IsFileRegistered);
            Assert.False(afterRemove.HasOutdatedPath);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            try { Directory.Delete(_sandboxRoot, recursive: true); } catch { }
        }
    }
}
