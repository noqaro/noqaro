using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Workbench.Accounts;
using Noqaro.Extensibility;
using R3;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Features.Accounts;

internal sealed partial class AccountPopupViewModel : ViewModelBase, IDisposable
{
    private readonly AccountService _accounts;
    private readonly SettingsDialogLauncher _settingsLauncher;
    private readonly ILocalization _localization;
    private readonly IDisposable _catalogSub;
    private readonly IDisposable _grantsSub;

    public AccountPopupViewModel(
        AccountService accounts,
        SettingsDialogLauncher settingsLauncher,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _accounts = accounts;
        _settingsLauncher = settingsLauncher;
        _localization = localization;

        _catalogSub = accounts.Catalog.Subscribe(ui.OnUi<AccountCatalogSnapshot>(ApplyCatalog));
        _grantsSub = accounts.Grants.Subscribe(ui.OnUi<ImmutableArray<AccountAccessGrant>>(ApplyGrants));
    }

    public ObservableCollection<AccountProviderItemViewModel> Providers { get; } = [];

    [ObservableProperty]
    public partial bool HasProviders { get; private set; }

    [ObservableProperty]
    public partial bool IsSignedIn { get; private set; }

    [ObservableProperty]
    public partial string AvatarInitials { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string TriggerTooltip { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsPopupOpen { get; set; }

    [ObservableProperty]
    public partial bool HasAuthorizedExtensions { get; private set; }

    [ObservableProperty]
    public partial string AuthorizedExtensionsText { get; private set; } = string.Empty;

    protected override void OnLocaleChanged()
    {
        ApplyCatalog(_accounts.Current);
        ApplyGrants(_accounts.Grants.Current);
    }

    [RelayCommand]
    private void TogglePopup() => IsPopupOpen = !IsPopupOpen;

    [RelayCommand]
    private async Task ManageAccountsAsync()
    {
        IsPopupOpen = false;
        await _settingsLauncher.ShowOrActivateAsync(AccountsSettingsSection.Id.Value).ConfigureAwait(true);
    }

    private async Task SignInAsync(AccountProviderId providerId)
    {
        IsPopupOpen = false;
        await _accounts.GetSessionAsync(providerId, AccountSessionMode.Interactive).ConfigureAwait(true);
    }

    private async Task SignOutAsync(AccountProviderId providerId, string accountId) =>
        await _accounts.SignOutAsync(providerId, accountId).ConfigureAwait(true);

    private void ApplyCatalog(AccountCatalogSnapshot snapshot)
    {
        Providers.Clear();
        AccountInfo? primary = null;

        foreach (var provider in snapshot.Providers)
        {
            var accountItems = ImmutableArray.CreateBuilder<AccountItemViewModel>(provider.Accounts.Length);
            foreach (var account in provider.Accounts)
            {
                primary ??= account;
                accountItems.Add(new AccountItemViewModel(provider.Id, account, SignOutAsync));
            }

            var status = accountItems.Count > 0
                ? _localization[L10n.AccountsStatusSignedIn]
                : _localization[L10n.AccountsStatusSignedOut];

            Providers.Add(new AccountProviderItemViewModel(
                provider,
                _localization[provider.DisplayName],
                status,
                accountItems.MoveToImmutable(),
                SignInAsync));
        }

        HasProviders = !snapshot.Providers.IsEmpty;
        IsSignedIn = primary is not null;
        AvatarInitials = primary is not null ? AccountInitials.From(primary) : string.Empty;
        TriggerTooltip = primary is not null
            ? $"{_localization[L10n.AccountsTooltip]} ({primary.DisplayName})"
            : _localization[L10n.AccountsTooltip];

        if (!HasProviders)
            IsPopupOpen = false;
    }

    private void ApplyGrants(ImmutableArray<AccountAccessGrant> grants)
    {
        var distinctExtensions = grants.Select(static g => g.ExtensionId).Distinct().Count();
        HasAuthorizedExtensions = distinctExtensions > 0;
        AuthorizedExtensionsText = distinctExtensions > 0
            ? _localization.Format(L10n.AccountsPopupAuthorizedExtensions, ("count", distinctExtensions))
            : string.Empty;
    }

    public void Dispose()
    {
        _catalogSub.Dispose();
        _grantsSub.Dispose();
    }
}
