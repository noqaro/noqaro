using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Noqaro.Workbench.Accounts;
using Noqaro.Workbench.Extensibility;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Accounts;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Shell.Threading;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class AccountPlatformE2ETests : IDisposable
{
    private readonly string _sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-accounts-e2e-{Guid.NewGuid():N}");

    [AvaloniaFact]
    public async Task TitleBarAccountButton_HiddenWithoutProviders_VisibleAndReactiveWithProvider()
    {
        var ct = TestContext.Current.CancellationToken;
        var homeDir = Path.Combine(_sandboxRoot, "home");

        await using var wb = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: true, ct: ct);

        var popupVm = wb.Get<AccountPopupViewModel>();
        var accountButton = wb.Window.FindControl<Button>("AccountButton");
        Assert.NotNull(accountButton);

        // 1. With zero registered providers, TitleBar account button stays hidden
        Assert.False(popupVm.HasProviders);
        Assert.False(accountButton.IsVisible);

        // 2. Mount an account provider contribution dynamically
        var owner = new ExtensionId("acme.auth");
        var providerId = new AccountProviderId("acme.auth/cloud");
        var provider = new InMemoryAccountProvider(providerId);
        var registry = wb.Get<ContributionRegistry>();
        registry.Mount(owner, ExtensionContributionSet.Empty(owner) with
        {
            AccountProviders =
            [
                new AccountProviderContributionItem(
                    new AccountProviderEntry(providerId, new ScopedLocalizationKey(owner, "acme-cloud")),
                    owner,
                    _ => provider)
            ]
        });

        Dispatcher.UIThread.RunJobs();
        Assert.True(popupVm.HasProviders);
        Assert.True(accountButton.IsVisible);
        Assert.False(popupVm.IsSignedIn);

        // 3. Sign in interactively -> avatar initials appear
        var accounts = wb.Get<AccountService>();
        var signIn = await accounts.GetSessionAsync(providerId, AccountSessionMode.Interactive, cancellationToken: ct);
        Assert.IsType<AccountSessionAcquired>(signIn.Value);

        Dispatcher.UIThread.RunJobs();
        Assert.True(popupVm.IsSignedIn);
        Assert.Equal("AL", popupVm.AvatarInitials);

        // 4. Settings -> Accounts ViewModel shows provider and supports grant revocation
        var consumerId = new ExtensionId("other.sync");
        await accounts.Grants.GrantAsync(consumerId, providerId, ct);
        Dispatcher.UIThread.RunJobs();

        using var settingsVm = new AccountsSettingsViewModel(
            accounts,
            wb.Get<ExtensionStateStore>(),
            wb.Get<ILocalization>(),
            wb.Get<IUiDispatcher>());

        Dispatcher.UIThread.RunJobs();
        Assert.True(settingsVm.HasProviders);
        Assert.True(settingsVm.HasGrants);
        var grantRow = Assert.Single(settingsVm.Grants);
        Assert.Equal(consumerId.Value, grantRow.ExtensionIdText);

        grantRow.RevokeCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(settingsVm.HasGrants);
        Assert.False(popupVm.HasAuthorizedExtensions);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            try { Directory.Delete(_sandboxRoot, recursive: true); }
            catch { }
        }
    }

    private sealed class InMemoryAccountProvider(AccountProviderId providerId) : IAccountProvider
    {
        private AccountInfo? _account;

        public Task<ImmutableArray<AccountInfo>> GetAccountsAsync(CancellationToken ct = default) =>
            Task.FromResult(_account is null ? ImmutableArray<AccountInfo>.Empty : [_account]);

        public Task<AccountSessionResult> GetSessionAsync(AccountSessionOptions options, CancellationToken ct = default)
        {
            if (_account is null && options.Mode == AccountSessionMode.Silent)
                return Task.FromResult<AccountSessionResult>(new AccountSignInRequired(providerId));

            _account ??= new AccountInfo("ada", "Ada Lovelace", "ada@example.com");
            return Task.FromResult<AccountSessionResult>(
                new AccountSessionAcquired(new AccountSession(providerId, _account, "e2e-token")));
        }

        public Task<AccountSignOutResult> SignOutAsync(string accountId, CancellationToken ct = default)
        {
            if (_account?.Id != accountId)
                return Task.FromResult<AccountSignOutResult>(new AccountNotFound(providerId, accountId));
            _account = null;
            return Task.FromResult<AccountSignOutResult>(new AccountSignedOut(providerId, accountId));
        }
    }
}
