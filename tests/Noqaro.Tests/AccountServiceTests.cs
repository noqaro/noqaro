using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Workbench.Accounts;
using Noqaro.Workbench.Extensibility;
using Noqaro.Extensibility;
using R3;
using Noqaro.Workbench.Home;
using Xunit;

namespace Noqaro.Tests;

public sealed class AccountServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"noqaro-accounts-{Guid.NewGuid():N}");

    [Fact]
    public async Task Host_SignIn_And_SignOut_UpdatesCatalogSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        var providerId = new AccountProviderId("acme.auth/cloud");
        var provider = new FakeAccountProvider(providerId);
        using var env = CreateEnv(providerId, new ExtensionId("acme.auth"), provider);

        await env.Service.RefreshAllAsync(ct);

        var initial = Assert.Single(env.Service.Current.Providers);
        Assert.Equal(providerId, initial.Id);
        Assert.Empty(initial.Accounts);

        // Silent before sign-in returns AccountSignInRequired
        var silentBefore = await env.Service.GetSessionAsync(providerId, AccountSessionMode.Silent, cancellationToken: ct);
        Assert.IsType<AccountSignInRequired>(silentBefore.Value);

        // Interactive sign-in acquires session and updates catalog
        var acquired = await env.Service.GetSessionAsync(providerId, AccountSessionMode.Interactive, cancellationToken: ct);
        var session = Assert.IsType<AccountSessionAcquired>(acquired.Value).Session;
        Assert.Equal("ada", session.Account.Id);
        Assert.Equal("token-1", session.AccessToken);

        var afterSignIn = Assert.Single(env.Service.Current.Providers);
        Assert.Equal("Ada Lovelace", Assert.Single(afterSignIn.Accounts).DisplayName);

        // Sign out clears catalog
        var signedOut = await env.Service.SignOutAsync(providerId, "ada", ct);
        Assert.IsType<AccountSignedOut>(signedOut.Value);
        Assert.Empty(Assert.Single(env.Service.Current.Providers).Accounts);
    }

    [Fact]
    public async Task ProviderHost_NotifyAccountsChanged_RefreshesCatalog()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = new ExtensionId("acme.auth");
        var providerId = new AccountProviderId("acme.auth/cloud");
        var provider = new FakeAccountProvider(providerId);
        using var env = CreateEnv(providerId, owner, provider);

        await env.Service.RefreshAllAsync(ct);

        var tcs = new TaskCompletionSource<AccountCatalogSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = env.Service.Catalog.Subscribe(snap =>
        {
            if (snap.Providers.Length == 1 && snap.Providers[0].Accounts.Length == 1)
                tcs.TrySetResult(snap);
        });

        provider.AddExternalAccount(new AccountInfo("grace", "Grace Hopper", "grace@example.com"));
        provider.NotifyChanged();

        var updated = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal("grace", Assert.Single(updated.Providers[0].Accounts).Id);
    }

    [Fact]
    public async Task ScopedExtension_ConsentFlow_GrantPersistAndRevoke()
    {
        var ct = TestContext.Current.CancellationToken;
        var providerOwner = new ExtensionId("acme.auth");
        var consumer = new ExtensionId("other.sync");
        var providerId = new AccountProviderId("acme.auth/cloud");
        var provider = new FakeAccountProvider(providerId);
        var consent = new StubConsentPort { Approve = false };

        var homeDir = Path.Combine(_tempRoot, "home");
        Directory.CreateDirectory(homeDir);
        await using var home = new AppHome(homeDir);
        using var env = CreateEnv(providerId, providerOwner, provider, consent, home);

        await env.Service.RefreshAllAsync(ct);
        await env.Service.GetSessionAsync(providerId, AccountSessionMode.Interactive, cancellationToken: ct);

        var scoped = env.Service.CreateScoped(consumer);

        // Silent without grant -> denied without prompting
        var silentDenied = await scoped.GetSessionAsync(providerId, AccountSessionMode.Silent, cancellationToken: ct);
        Assert.IsType<AccountAccessDenied>(silentDenied.Value);
        Assert.Equal(0, consent.PromptCount);

        // Interactive when user denies -> denied and not granted
        var interactiveDenied = await scoped.GetSessionAsync(providerId, AccountSessionMode.Interactive, "Sync settings", cancellationToken: ct);
        Assert.IsType<AccountAccessDenied>(interactiveDenied.Value);
        Assert.Equal(1, consent.PromptCount);
        Assert.False(env.Service.Grants.IsGranted(consumer, providerId));

        // Interactive when user approves -> granted and persisted
        consent.Approve = true;
        var approved = await scoped.GetSessionAsync(providerId, AccountSessionMode.Interactive, "Sync settings", cancellationToken: ct);
        Assert.IsType<AccountSessionAcquired>(approved.Value);
        Assert.Equal(2, consent.PromptCount);
        Assert.True(env.Service.Grants.IsGranted(consumer, providerId));

        // Subsequent silent call succeeds without re-prompting
        var silentAllowed = await scoped.GetSessionAsync(providerId, AccountSessionMode.Silent, cancellationToken: ct);
        Assert.IsType<AccountSessionAcquired>(silentAllowed.Value);
        Assert.Equal(2, consent.PromptCount);

        // Persistence check: fresh AccountGrantStore reloads the grant
        using var reloaded = await AccountGrantStore.CreateAsync(home, NullLogger<AccountGrantStore>.Instance, ct);
        Assert.True(reloaded.IsGranted(consumer, providerId));

        // Uninstalling the extension auto-revokes its grants
        await env.Service.OnExtensionUninstalledAsync(consumer, purgeData: false, ct);
        Assert.False(env.Service.Grants.IsGranted(consumer, providerId));
    }

    [Fact]
    public async Task ProviderOwnerExtension_DoesNotRequireConsentPrompt()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = new ExtensionId("acme.auth");
        var providerId = new AccountProviderId("acme.auth/cloud");
        var provider = new FakeAccountProvider(providerId);
        var consent = new StubConsentPort { Approve = false };
        using var env = CreateEnv(providerId, owner, provider, consent);

        await env.Service.RefreshAllAsync(ct);
        var scoped = env.Service.CreateScoped(owner);

        var result = await scoped.GetSessionAsync(providerId, AccountSessionMode.Interactive, cancellationToken: ct);
        Assert.IsType<AccountSessionAcquired>(result.Value);
        Assert.Equal(0, consent.PromptCount);
    }

    [Fact]
    public async Task ConcurrentRefreshAndSessionCalls_ActivateSingletonProviderOnce_WithoutDisposingActiveInstance()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = new ExtensionId("acme.auth");
        var providerId = new AccountProviderId("acme.auth/cloud");
        var provider = new FakeAccountProvider(providerId);
        var activationCount = 0;

        var registry = new ContributionRegistry();
        var item = new AccountProviderContributionItem(
            new AccountProviderEntry(providerId, new ScopedLocalizationKey(owner, "acme-cloud")),
            owner,
            _ =>
            {
                Interlocked.Increment(ref activationCount);
                Thread.SpinWait(5_000);
                return provider;
            });
        registry.Mount(owner, ExtensionContributionSet.Empty(owner) with { AccountProviders = [item] });

        using var grants = new AccountGrantStore(null, NullLogger<AccountGrantStore>.Instance);
        using var service = new AccountService(registry, grants);

        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => service.RefreshAllAsync(ct), ct))
            .ToArray();
        await Task.WhenAll(tasks);

        Assert.Equal(1, Volatile.Read(ref activationCount));

        var tcs = new TaskCompletionSource<AccountCatalogSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = service.Catalog.Subscribe(snap =>
        {
            if (snap.Providers is [{ Accounts: [{ Id: "hopper" }] }])
                tcs.TrySetResult(snap);
        });

        provider.AddExternalAccount(new AccountInfo("hopper", "Grace Hopper", "grace@example.com"));
        provider.NotifyChanged();

        var updated = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal("hopper", Assert.Single(updated.Providers[0].Accounts).Id);
        registry.Dispose();
    }

    private static TestEnv CreateEnv(
        AccountProviderId providerId,
        ExtensionId owner,
        FakeAccountProvider provider,
        IAccountConsentPort? consent = null,
        AppHome? home = null)
    {
        var registry = new ContributionRegistry();
        var item = new AccountProviderContributionItem(
            new AccountProviderEntry(providerId, new ScopedLocalizationKey(owner, "acme-cloud")),
            owner,
            _ => provider);
        var set = ExtensionContributionSet.Empty(owner) with { AccountProviders = [item] };
        registry.Mount(owner, set);

        var services = new ServiceCollection().BuildServiceProvider();
        var grants = new AccountGrantStore(home, NullLogger<AccountGrantStore>.Instance);
        var accountService = new AccountService(registry, grants, consent);
        return new TestEnv(registry, services, grants, accountService);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); }
            catch { }
        }
    }

    private sealed class TestEnv(
        ContributionRegistry registry,
        ServiceProvider services,
        AccountGrantStore grants,
        AccountService service) : IDisposable
    {
        public AccountService Service => service;

        public void Dispose()
        {
            service.Dispose();
            grants.Dispose();
            registry.Dispose();
            services.Dispose();
        }
    }

    private sealed class StubConsentPort : IAccountConsentPort
    {
        public bool Approve { get; set; }
        public int PromptCount { get; private set; }

        public Task<bool> ConfirmExtensionAccessAsync(
            ExtensionId extensionId,
            string extensionDisplayName,
            AccountProviderId providerId,
            string providerDisplayName,
            string? reason,
            CancellationToken ct = default)
        {
            PromptCount++;
            return Task.FromResult(Approve);
        }
    }

    private sealed class FakeAccountProvider(AccountProviderId providerId) : IAccountProvider, IDisposable
    {
        private readonly List<AccountInfo> _accounts = [];
        private readonly Subject<Unit> _accountsChanged = new();
        private int _tokenSeq;

        public Observable<Unit> AccountsChanged => _accountsChanged;

        public void NotifyChanged() => _accountsChanged.OnNext(Unit.Default);

        public void Dispose() => _accountsChanged.Dispose();

        public void AddExternalAccount(AccountInfo account) => _accounts.Add(account);

        public Task<ImmutableArray<AccountInfo>> GetAccountsAsync(CancellationToken ct = default) =>
            Task.FromResult(_accounts.ToImmutableArray());

        public Task<AccountSessionResult> GetSessionAsync(AccountSessionOptions options, CancellationToken ct = default)
        {
            if (_accounts.Count > 0 && options.Mode != AccountSessionMode.ForceNew)
            {
                var existing = _accounts[0];
                return Task.FromResult<AccountSessionResult>(
                    new AccountSessionAcquired(new AccountSession(providerId, existing, $"token-{_tokenSeq}")));
            }

            if (options.Mode == AccountSessionMode.Silent)
                return Task.FromResult<AccountSessionResult>(new AccountSignInRequired(providerId));

            var account = new AccountInfo("ada", "Ada Lovelace", "ada@example.com");
            _accounts.Clear();
            _accounts.Add(account);
            _tokenSeq++;
            return Task.FromResult<AccountSessionResult>(
                new AccountSessionAcquired(new AccountSession(providerId, account, $"token-{_tokenSeq}")));
        }

        public Task<AccountSignOutResult> SignOutAsync(string accountId, CancellationToken ct = default)
        {
            var removed = _accounts.RemoveAll(a => a.Id == accountId) > 0;
            return Task.FromResult<AccountSignOutResult>(
                removed ? new AccountSignedOut(providerId, accountId) : new AccountNotFound(providerId, accountId));
        }
    }
}
