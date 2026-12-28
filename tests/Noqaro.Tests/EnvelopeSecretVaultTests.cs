using System.Security.Cryptography;
using System.Text;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Secrets;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class EnvelopeSecretVaultTests
{
    private const int FastKdfIterations = 1_000;

    private sealed class StubPromptPort : ISecretPromptPort
    {
        public Func<SecretInputPromptContext, string?> SecretHandler { get; set; } = _ => "prompted-secret";
        public Func<(string MasterPassword, string AntiPhishingPhrase)?> CreateMasterPasswordHandler { get; set; } =
            () => ("master-pass-1234", "苍山负雪");
        public Func<VaultUnlockContext, VaultUnlockAttempt?> UnlockHandler { get; set; } =
            _ => new VaultUnlockAttempt("master-pass-1234", UsedPin: false);
        public Func<(string CurrentPassword, string NewPassword)?> ChangeMasterPasswordHandler { get; set; } = () => null;
        public Func<bool, (string Pin, bool PersistAcrossRestarts)?> SetPinHandler { get; set; } = _ => null;
        public Func<string, string?> EditPhraseHandler { get; set; } = _ => null;

        public int CreateCalls { get; private set; }
        public int UnlockCalls { get; private set; }
        public List<VaultUnlockContext> UnlockContexts { get; } = [];
        public List<VaultUnlockAttemptResult> UnlockResults { get; } = [];

        public Task<string?> PromptSecretAsync(SecretInputPromptContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(SecretHandler(context));

        public Task<(string MasterPassword, string AntiPhishingPhrase)?> PromptCreateMasterPasswordAsync(CancellationToken cancellationToken = default)
        {
            CreateCalls++;
            return Task.FromResult(CreateMasterPasswordHandler());
        }

        public async Task<bool> PromptUnlockVaultAsync(
            VaultUnlockContext context,
            Func<VaultUnlockAttempt, CancellationToken, Task<VaultUnlockAttemptResult>> tryUnlock,
            Func<CancellationToken, Task<bool>> resetVault,
            CancellationToken cancellationToken = default)
        {
            UnlockCalls++;
            UnlockContexts.Add(context);
            var attempt = UnlockHandler(context);
            if (attempt is null)
                return false;

            var result = await tryUnlock(attempt, cancellationToken).ConfigureAwait(false);
            UnlockResults.Add(result);
            return result.Value is VaultUnlocked;
        }

        public async Task<(string CurrentPassword, string NewPassword)?> PromptChangeMasterPasswordAsync(
            string antiPhishingPhrase,
            Func<string, CancellationToken, Task<bool>> verifyCurrentPassword,
            CancellationToken cancellationToken = default)
        {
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
            CancellationToken cancellationToken = default) =>
            Task.FromResult(SetPinHandler(initialPersistAcrossRestarts));

        public Task<string?> PromptEditAntiPhishingPhraseAsync(
            string currentPhrase,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(EditPhraseHandler(currentPhrase));
    }

    private static Task<AppHome> CreateInMemoryHomeAsync() => AppHome.CreateAsync(new MemoryFileSystemAsync(), UPath.Root, ct: TestContext.Current.CancellationToken);

    [Fact]
    public async Task UninitializedVault_ReadsReturnNotFoundOrEmpty_WithoutPrompting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = await CreateInMemoryHomeAsync();
        var prompt = new StubPromptPort();
        using var vault = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: TestContext.Current.CancellationToken);

        var owner = new ExtensionId("acme.alpha");
        var key = new SecretKey("api-token");

        Assert.Equal(SecretVaultState.Uninitialized, vault.State.CurrentValue);

        Assert.IsType<SecretNotFound>((await vault.GetForExtensionAsync(owner, key, SecretAccessMode.Interactive, ct)).Value);
        Assert.IsType<SecretNotFound>((await vault.GetMetadataAsync(owner, key, SecretAccessMode.Interactive, ct)).Value);
        var list = Assert.IsType<SecretsListed>((await vault.ListAsync(owner, SecretAccessMode.Interactive, ct)).Value);
        Assert.Empty(list.Items);

        Assert.Equal(0, prompt.CreateCalls);
        Assert.Equal(0, prompt.UnlockCalls);
        Assert.Equal(SecretVaultState.Uninitialized, vault.State.CurrentValue);
    }

    [Fact]
    public async Task SetGetDelete_RoundTripsEncryptedAndBlindedOnDisk()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = await CreateInMemoryHomeAsync();
        var prompt = new StubPromptPort();
        using var vault = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: TestContext.Current.CancellationToken);

        var owner = new ExtensionId("acme.alpha");
        var key = new SecretKey("api-token");
        const string plaintext = "sk-live-super-secret-value-987654321";

        var stored = await vault.SetForExtensionAsync(
            owner,
            key,
            plaintext,
            new SecretOptions { DisplayName = "API Token" },
            ct);
        Assert.IsType<SecretStored>(stored.Value);
        Assert.Equal(1, prompt.CreateCalls);
        Assert.Equal(SecretVaultState.Unlocked, vault.State.CurrentValue);

        var read = await vault.GetForExtensionAsync(owner, key, SecretAccessMode.Silent, ct);
        var secretValue = Assert.IsType<SecretValue>(read.Value);
        Assert.Equal(plaintext, secretValue.Plaintext);

        var meta = Assert.IsType<SecretMetadataFound>((await vault.GetMetadataAsync(owner, key, SecretAccessMode.Silent, ct)).Value);
        Assert.Equal("API Token", meta.Metadata.DisplayName);

        // Blind vault files must not leak extension ID, secret key, or plaintext
        var vaultFiles = await home.Data.EnumerateFilesAsync((UPath)"/.vault", "*", SearchOption.AllDirectories, ct).ToListAsync(ct);
        Assert.NotEmpty(vaultFiles);
        foreach (var path in vaultFiles)
        {
            var raw = await home.Data.ReadAllBytesAsync(path, ct);
            var text = Encoding.UTF8.GetString(raw);
            Assert.DoesNotContain("acme.alpha", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("api-token", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(plaintext, text, StringComparison.Ordinal);
        }

        var deleted = await vault.DeleteAsync(owner, key, ct);
        Assert.IsType<SecretDeleted>(deleted.Value);
        Assert.IsType<SecretNotFound>((await vault.GetForExtensionAsync(owner, key, SecretAccessMode.Silent, ct)).Value);
    }

    [Fact]
    public async Task TamperedVaultFile_RejectsAuthentication()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = await CreateInMemoryHomeAsync();
        var prompt = new StubPromptPort();
        using var vault = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: TestContext.Current.CancellationToken);

        var owner = new ExtensionId("acme.tamper");
        var key = new SecretKey("token");

        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(owner, key, "integrity-value", null, ct)).Value);

        var catalogPath = await home.Data
            .EnumerateFilesAsync((UPath)"/.vault", $"*{VaultFormatSpec.CatalogFileExtension}", ct)
            .SingleAsync(ct);
        var bytes = await home.Data.ReadAllBytesAsync(catalogPath, ct);
        bytes[^1] ^= 0xFF;
        await home.Data.WriteAllBytesAsync(catalogPath, bytes, ct);

        await Assert.ThrowsAsync<AuthenticationTagMismatchException>(
            () => vault.GetForExtensionAsync(owner, key, SecretAccessMode.Silent, ct));
    }

    [Fact]
    public async Task AntiPhishingPhrase_EnforcesValidation_PersistsAcrossRestart_AndUpdatesCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = await CreateInMemoryHomeAsync();
        var prompt = new StubPromptPort();
        using var vault = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(VaultFormatSpec.IsValidAntiPhishingPhrase(""));
        Assert.False(VaultFormatSpec.IsValidAntiPhishingPhrase("123456789"));
        Assert.False(VaultFormatSpec.IsValidAntiPhishingPhrase("hello world"));
        Assert.False(VaultFormatSpec.IsValidAntiPhishingPhrase("abc!"));
        Assert.True(VaultFormatSpec.IsValidAntiPhishingPhrase("苍山负雪"));
        Assert.True(VaultFormatSpec.IsValidAntiPhishingPhrase("NQR2026"));

        Assert.False(await vault.InitializeWithMasterPasswordAsync("master-pass-1234", "bad phrase!", ct));
        Assert.True(await vault.InitializeWithMasterPasswordAsync("master-pass-1234", "苍山负雪", ct));
        Assert.Equal("苍山负雪", vault.AntiPhishingPhrase);

        // Cold restart preserves AntiPhishingPhrase while Locked so Unlock sheet can display it
        using var restarted = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: ct);
        Assert.Equal(SecretVaultState.Locked, restarted.State.CurrentValue);
        Assert.Equal("苍山负雪", restarted.AntiPhishingPhrase);

        Assert.True(await restarted.PromptUnlockAsync("Acme", ct));
        Assert.Equal("苍山负雪", prompt.UnlockContexts[^1].AntiPhishingPhrase);

        Assert.False(await restarted.UpdateAntiPhishingPhraseAsync("too-long-phrase", ct));
        Assert.True(await restarted.UpdateAntiPhishingPhraseAsync("星河88", ct));
        Assert.Equal("星河88", restarted.AntiPhishingPhrase);
    }

    [Fact]
    public async Task Lock_SilentModeReturnsLocked_AndInteractiveSingleFlightsConcurrentUnlock()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = await CreateInMemoryHomeAsync();
        var prompt = new StubPromptPort();
        using var vault = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: TestContext.Current.CancellationToken);

        var owner = new ExtensionId("acme.concurrent");
        var key = new SecretKey("token");

        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(owner, key, "val-1", null, ct)).Value);
        vault.Lock();
        Assert.Equal(SecretVaultState.Locked, vault.State.CurrentValue);

        // Silent mode never prompts
        Assert.IsType<SecretVaultLocked>((await vault.GetForExtensionAsync(owner, key, SecretAccessMode.Silent, ct)).Value);
        Assert.Equal(0, prompt.UnlockCalls);

        // Concurrent interactive reads coalesce into a single unlock prompt
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var promptCount = 0;
        var blockingPrompt = new BlockingUnlockPromptPort("master-pass-1234", gate, () => Interlocked.Increment(ref promptCount));
        using var vault2 = await EnvelopeSecretVault.CreateAsync(home, blockingPrompt, kdfIterations: FastKdfIterations, cancellationToken: ct);

        var t1 = vault2.GetForExtensionAsync(owner, key, SecretAccessMode.Interactive, ct);
        var t2 = vault2.GetForExtensionAsync(owner, key, SecretAccessMode.Interactive, ct);
        var t3 = vault2.GetForExtensionAsync(owner, key, SecretAccessMode.Interactive, ct);

        gate.SetResult(true);
        var results = await Task.WhenAll(t1, t2, t3);

        Assert.Equal(1, promptCount);
        foreach (var r in results)
            Assert.Equal("val-1", Assert.IsType<SecretValue>(r.Value).Plaintext);
    }

    [Fact]
    public async Task ChangeMasterPassword_RotatesHeaderWithoutReencryptingEntries()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = await CreateInMemoryHomeAsync();
        var prompt = new StubPromptPort();
        using var vault = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: TestContext.Current.CancellationToken);

        var extA = new ExtensionId("acme.one");
        var extB = new ExtensionId("acme.two");
        var key = new SecretKey("key");

        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(extA, key, "alpha-val", null, ct)).Value);
        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(extB, key, "beta-val", null, ct)).Value);

        Assert.True(await vault.ChangeMasterPasswordAsync("master-pass-1234", "new-master-pass-5678", ct));

        vault.Lock();

        // Old password fails
        prompt.UnlockHandler = _ => new VaultUnlockAttempt("master-pass-1234", UsedPin: false);
        Assert.IsType<SecretVaultLocked>((await vault.GetForExtensionAsync(extA, key, SecretAccessMode.Interactive, ct)).Value);
        Assert.IsType<VaultWrongMasterPassword>(prompt.UnlockResults[^1].Value);

        // New password unlocks both extensions' secrets
        prompt.UnlockHandler = _ => new VaultUnlockAttempt("new-master-pass-5678", UsedPin: false);
        Assert.Equal("alpha-val", Assert.IsType<SecretValue>((await vault.GetForExtensionAsync(extA, key, SecretAccessMode.Interactive, ct)).Value).Plaintext);
        Assert.Equal("beta-val", Assert.IsType<SecretValue>((await vault.GetForExtensionAsync(extB, key, SecretAccessMode.Silent, ct)).Value).Plaintext);
    }

    [Fact]
    public async Task QuickPin_SupportsSessionAndPersistentModes_AndRevokesAfterFiveWrongAttempts()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = await CreateInMemoryHomeAsync();
        var prompt = new StubPromptPort();
        using var vault = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: TestContext.Current.CancellationToken);

        var owner = new ExtensionId("acme.pin");
        var key = new SecretKey("token");
        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(owner, key, "pin-secret", null, ct)).Value);

        // 1. Session-only PIN: no pin.json on disk, works while process alive
        Assert.True(await vault.SetPinAsync("1234", persistAcrossRestarts: false, ct));
        Assert.True(vault.IsPinConfigured);
        Assert.False(vault.IsPinPersistent);
        Assert.False(await home.State.FileExistsAsync((UPath)"/.vault/pin.json", TestContext.Current.CancellationToken));

        vault.Lock();
        prompt.UnlockHandler = _ => new VaultUnlockAttempt("1234", UsedPin: true);
        Assert.Equal("pin-secret", Assert.IsType<SecretValue>((await vault.GetForExtensionAsync(owner, key, SecretAccessMode.Interactive, ct)).Value).Plaintext);

        // 2. Persistent PIN: writes state/.vault/pin.json and survives fresh vault instance
        Assert.True(await vault.SetPinAsync("567890", persistAcrossRestarts: true, ct));
        Assert.True(vault.IsPinConfigured);
        Assert.True(vault.IsPinPersistent);
        Assert.True(await home.State.FileExistsAsync((UPath)"/.vault/pin.json", TestContext.Current.CancellationToken));

        using var restartedVault = await EnvelopeSecretVault.CreateAsync(home, prompt, kdfIterations: FastKdfIterations, cancellationToken: ct);
        Assert.Equal(SecretVaultState.Locked, restartedVault.State.CurrentValue);
        Assert.True(restartedVault.IsPinConfigured);

        prompt.UnlockHandler = _ => new VaultUnlockAttempt("567890", UsedPin: true);
        Assert.Equal("pin-secret", Assert.IsType<SecretValue>((await restartedVault.GetForExtensionAsync(owner, key, SecretAccessMode.Interactive, ct)).Value).Plaintext);

        // 3. 5 consecutive wrong PIN attempts revoke persistent PIN & delete pin.json without touching secrets
        restartedVault.Lock();
        prompt.UnlockHandler = _ => new VaultUnlockAttempt("999999", UsedPin: true);
        for (var i = 1; i <= VaultFormatSpec.MaxPinFailedAttempts; i++)
        {
            Assert.IsType<SecretVaultLocked>((await restartedVault.GetForExtensionAsync(owner, key, SecretAccessMode.Interactive, ct)).Value);
            if (i < VaultFormatSpec.MaxPinFailedAttempts)
            {
                var wrong = Assert.IsType<VaultWrongPin>(prompt.UnlockResults[^1].Value);
                Assert.Equal(VaultFormatSpec.MaxPinFailedAttempts - i, wrong.RemainingAttempts);
            }
            else
            {
                Assert.IsType<VaultPinRevoked>(prompt.UnlockResults[^1].Value);
            }
        }

        Assert.False(restartedVault.IsPinConfigured);
        Assert.False(await home.State.FileExistsAsync((UPath)"/.vault/pin.json", TestContext.Current.CancellationToken));

        // Master Password still unlocks and preserves the secret
        prompt.UnlockHandler = _ => new VaultUnlockAttempt("master-pass-1234", UsedPin: false);
        Assert.Equal("pin-secret", Assert.IsType<SecretValue>((await restartedVault.GetForExtensionAsync(owner, key, SecretAccessMode.Interactive, ct)).Value).Plaintext);
    }

    [Fact]
    public async Task AuditAndReset_IsolatesExtensionsAndWipesAllState()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = await CreateInMemoryHomeAsync();
        var prompt = new StubPromptPort();
        using var vault = await EnvelopeSecretVault.CreateAsync(
            home,
            prompt,
            resolveDisplayName: id => id.Value.ToUpperInvariant(),
            kdfIterations: FastKdfIterations,
            cancellationToken: ct);

        var extA = new ExtensionId("acme.alpha");
        var extB = new ExtensionId("acme.beta");
        var key = new SecretKey("shared-name");

        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(extA, key, "secret-a", new SecretOptions { DisplayName = "Alpha Key" }, ct)).Value);
        Assert.IsType<SecretStored>((await vault.SetForExtensionAsync(extB, key, "secret-b", new SecretOptions { DisplayName = "Beta Key" }, ct)).Value);

        // ScopedSecretStore enforces compile-time extension isolation
        var scopedA = new ScopedSecretStore(extA, vault);
        var scopedB = new ScopedSecretStore(extB, vault);
        Assert.Equal("secret-a", Assert.IsType<SecretValue>((await scopedA.GetAsync(key, SecretAccessMode.Silent, ct)).Value).Plaintext);
        Assert.Equal("secret-b", Assert.IsType<SecretValue>((await scopedB.GetAsync(key, SecretAccessMode.Silent, ct)).Value).Plaintext);

        // Audit list returns metadata for both extensions without exposing plaintext
        var audit = await vault.ListAllForAuditAsync(ct);
        Assert.Equal(2, audit.Length);
        Assert.Contains(audit, i => i.ExtensionId == extA && i.ExtensionDisplayName == "ACME.ALPHA" && i.Metadata.DisplayName == "Alpha Key");
        Assert.Contains(audit, i => i.ExtensionId == extB && i.ExtensionDisplayName == "ACME.BETA" && i.Metadata.DisplayName == "Beta Key");

        Assert.True(await vault.DeleteForAuditAsync(extA, key, ct));
        Assert.Single(await vault.ListAllForAuditAsync(ct));

        // Reset wipes everything
        await vault.ResetVaultAsync(ct);
        Assert.Equal(SecretVaultState.Uninitialized, vault.State.CurrentValue);
        Assert.False(await home.Data.FileExistsAsync((UPath)"/.vault/vault.json", TestContext.Current.CancellationToken));
    }

    private sealed class BlockingUnlockPromptPort(
        string password,
        TaskCompletionSource<bool> gate,
        Action onPrompt) : ISecretPromptPort
    {
        public Task<string?> PromptSecretAsync(SecretInputPromptContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<(string MasterPassword, string AntiPhishingPhrase)?> PromptCreateMasterPasswordAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<(string, string)?>((password, "苍山负雪"));

        public async Task<bool> PromptUnlockVaultAsync(
            VaultUnlockContext context,
            Func<VaultUnlockAttempt, CancellationToken, Task<VaultUnlockAttemptResult>> tryUnlock,
            Func<CancellationToken, Task<bool>> resetVault,
            CancellationToken cancellationToken = default)
        {
            onPrompt();
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            var res = await tryUnlock(new VaultUnlockAttempt(password, UsedPin: false), cancellationToken).ConfigureAwait(false);
            return res.Value is VaultUnlocked;
        }

        public Task<(string CurrentPassword, string NewPassword)?> PromptChangeMasterPasswordAsync(
            string antiPhishingPhrase,
            Func<string, CancellationToken, Task<bool>> verifyCurrentPassword,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<(string, string)?>(null);

        public Task<(string Pin, bool PersistAcrossRestarts)?> PromptSetPinAsync(
            string antiPhishingPhrase,
            bool initialPersistAcrossRestarts,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<(string, bool)?>(null);

        public Task<string?> PromptEditAntiPhishingPhraseAsync(
            string currentPhrase,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }
}
