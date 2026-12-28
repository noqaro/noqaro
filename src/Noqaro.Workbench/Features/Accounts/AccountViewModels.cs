using System.Collections.Immutable;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Features.Accounts;

internal sealed class AccountItemViewModel(
    AccountProviderId providerId,
    AccountInfo account,
    Func<AccountProviderId, string, Task> signOutAsync)
{
    public string DisplayName => account.DisplayName;
    public string Subtitle => account.Email ?? account.Id;
    public string Initials => AccountInitials.From(account);
    public IAsyncRelayCommand SignOutCommand { get; } = new AsyncRelayCommand(() => signOutAsync(providerId, account.Id));
}

internal sealed class AccountProviderItemViewModel(
    AccountProviderState provider,
    string displayName,
    string statusLabel,
    ImmutableArray<AccountItemViewModel> accounts,
    Func<AccountProviderId, Task> signInAsync)
{
    public AccountProviderId Id => provider.Id;
    public string DisplayName => displayName;
    public string StatusLabel => statusLabel;
    public IconSource Icon => provider.Icon;
    public bool HasIcon => !provider.Icon.IsNone;
    public ImmutableArray<AccountItemViewModel> Accounts => accounts;
    public bool IsSignedIn => !accounts.IsEmpty;
    public bool CanAddAccount => accounts.IsEmpty || provider.SupportsMultipleAccounts;
    public IAsyncRelayCommand SignInCommand { get; } = new AsyncRelayCommand(() => signInAsync(provider.Id));
}

internal static class AccountInitials
{
    public static string From(AccountInfo account)
    {
        var source = !string.IsNullOrWhiteSpace(account.DisplayName)
            ? account.DisplayName
            : account.Email ?? account.Id;

        if (string.IsNullOrWhiteSpace(source))
            return "?";

        var parts = source.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";

        var trimmed = source.Trim();
        return trimmed.Length >= 2
            ? $"{char.ToUpperInvariant(trimmed[0])}{char.ToUpperInvariant(trimmed[1])}"
            : $"{char.ToUpperInvariant(trimmed[0])}";
    }
}
