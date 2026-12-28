using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Workbench.Accounts;
using Noqaro.Workbench.Extensibility;
using Noqaro.Extensibility;
using R3;
using Noqaro.Workbench.Features.Accounts;
using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Features.Settings;

internal sealed class AccountSettingsGrantRow(
    ExtensionId extensionId,
    string extensionDisplayName,
    AccountProviderId providerId,
    string providerDisplayName,
    Func<ExtensionId, AccountProviderId, Task> revoke)
{
    public string ExtensionDisplayName => extensionDisplayName;
    public string ExtensionIdText => extensionId.Value;
    public string ProviderDisplayName => providerDisplayName;
    public IRelayCommand RevokeCommand { get; } = new AsyncRelayCommand(() => revoke(extensionId, providerId));
}

internal sealed partial class AccountsSettingsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private readonly AccountService _accounts;
    private readonly ExtensionStateStore _extensions;
    private readonly ILocalization _localization;
    private readonly IDisposable _catalogSub;
    private readonly IDisposable _grantsSub;

    public AccountsSettingsViewModel(
        AccountService accounts,
        ExtensionStateStore extensions,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _accounts = accounts;
        _extensions = extensions;
        _localization = localization;

        _catalogSub = accounts.Catalog.Subscribe(ui.OnUi<AccountCatalogSnapshot>(ApplyCatalog));
        _grantsSub = accounts.Grants.Subscribe(ui.OnUi<ImmutableArray<AccountAccessGrant>>(ApplyGrants));
    }

    public ObservableCollection<AccountProviderItemViewModel> Providers { get; } = [];
    public ObservableCollection<AccountSettingsGrantRow> Grants { get; } = [];

    [ObservableProperty]
    public partial bool HasProviders { get; private set; }

    [ObservableProperty]
    public partial bool HasGrants { get; private set; }

    [ObservableProperty]
    public partial string ActionMessage { get; private set; } = string.Empty;

    public bool HasActionMessage => !string.IsNullOrWhiteSpace(ActionMessage);

    partial void OnActionMessageChanged(string value) => OnPropertyChanged(nameof(HasActionMessage));

    protected override void OnLocaleChanged()
    {
        ApplyCatalog(_accounts.Current);
        ApplyGrants(_accounts.Grants.Current);
    }

    private async Task SignInAsync(AccountProviderId providerId)
    {
        ActionMessage = string.Empty;
        var result = await _accounts.GetSessionAsync(providerId, AccountSessionMode.Interactive).ConfigureAwait(true);
        ActionMessage = result.Value switch
        {
            AccountSignInCanceled => _localization[L10n.AccountsSignInCanceled],
            AccountAuthFailed failed => _localization.Format(L10n.AccountsSignInFailed, ("reason", failed.Reason)),
            AccountAccessDenied denied => _localization.Format(L10n.AccountsSignInFailed, ("reason", denied.Reason)),
            _ => string.Empty
        };
    }

    private async Task SignOutAsync(AccountProviderId providerId, string accountId)
    {
        ActionMessage = string.Empty;
        var result = await _accounts.SignOutAsync(providerId, accountId).ConfigureAwait(true);
        if (result.Value is AccountAuthFailed failed)
            ActionMessage = _localization.Format(L10n.AccountsSignInFailed, ("reason", failed.Reason));
    }

    private Task RevokeGrantAsync(ExtensionId extensionId, AccountProviderId providerId) =>
        _accounts.RevokeGrantAsync(extensionId, providerId);

    private void ApplyCatalog(AccountCatalogSnapshot snapshot)
    {
        Providers.Clear();
        foreach (var provider in snapshot.Providers)
        {
            var rows = ImmutableArray.CreateBuilder<AccountItemViewModel>(provider.Accounts.Length);
            foreach (var account in provider.Accounts)
                rows.Add(new AccountItemViewModel(provider.Id, account, SignOutAsync));

            var status = rows.Count > 0
                ? _localization[L10n.AccountsStatusSignedIn]
                : _localization[L10n.AccountsStatusSignedOut];

            Providers.Add(new AccountProviderItemViewModel(
                provider,
                _localization[provider.DisplayName],
                status,
                rows.MoveToImmutable(),
                SignInAsync));
        }

        HasProviders = !snapshot.Providers.IsEmpty;
    }

    private void ApplyGrants(ImmutableArray<AccountAccessGrant> grants)
    {
        Grants.Clear();
        var providerNames = _accounts.Current.Providers.ToDictionary(
            static p => p.Id,
            p => _localization[p.DisplayName]);

        foreach (var grant in grants)
        {
            var extName = _extensions.Current.Records.TryGetValue(grant.ExtensionId, out var rec) && !string.IsNullOrWhiteSpace(rec.DisplayName)
                ? rec.DisplayName
                : grant.ExtensionId.Value;

            var providerName = providerNames.TryGetValue(grant.ProviderId, out var name)
                ? name
                : grant.ProviderId.Value;

            Grants.Add(new AccountSettingsGrantRow(
                grant.ExtensionId,
                extName,
                grant.ProviderId,
                providerName,
                RevokeGrantAsync));
        }

        HasGrants = !grants.IsEmpty;
    }

    public void Dispose()
    {
        _catalogSub.Dispose();
        _grantsSub.Dispose();
    }
}
