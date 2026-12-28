using System.Collections.Immutable;
using R3;

namespace Noqaro.Extensibility;

public enum AccountSessionMode
{
    Silent = 0,
    Interactive = 1,
    ForceNew = 2,
}

/// <summary>Public profile metadata for a signed-in account. Never contains credentials.</summary>
public sealed record AccountInfo(
    string Id,
    string DisplayName,
    string? Email = null,
    Uri? AvatarUri = null);

public sealed record AccountSession(
    AccountProviderId ProviderId,
    AccountInfo Account,
    string AccessToken,
    DateTimeOffset? ExpiresAt = null,
    ImmutableArray<string> Scopes = default)
{
    public ImmutableArray<string> Scopes { get; init; } = Scopes.IsDefault ? [] : Scopes;

    public bool Equals(AccountSession? other) =>
        other is not null &&
        ProviderId == other.ProviderId &&
        Equals(Account, other.Account) &&
        string.Equals(AccessToken, other.AccessToken, StringComparison.Ordinal) &&
        ExpiresAt == other.ExpiresAt &&
        Scopes.SequenceEqual(other.Scopes, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ProviderId);
        hash.Add(Account);
        hash.Add(AccessToken, StringComparer.Ordinal);
        hash.Add(ExpiresAt);
        foreach (var s in Scopes)
            hash.Add(s, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed record AccountSessionOptions
{
    public ImmutableArray<string> Scopes { get; init; } = [];
    public AccountSessionMode Mode { get; init; } = AccountSessionMode.Silent;
    public string? AccountId { get; init; }
    public string? Reason { get; init; }
}

public sealed record AccountProviderState(
    AccountProviderId Id,
    string DisplayName,
    bool SupportsMultipleAccounts,
    ImmutableArray<AccountInfo> Accounts,
    IconSource Icon = default)
{
    public ImmutableArray<AccountInfo> Accounts { get; init; } = Accounts.IsDefault ? [] : Accounts;

    public bool Equals(AccountProviderState? other) =>
        other is not null &&
        Id == other.Id &&
        string.Equals(DisplayName, other.DisplayName, StringComparison.Ordinal) &&
        SupportsMultipleAccounts == other.SupportsMultipleAccounts &&
        Equals(Icon, other.Icon) &&
        Accounts.SequenceEqual(other.Accounts);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        hash.Add(DisplayName, StringComparer.Ordinal);
        hash.Add(SupportsMultipleAccounts);
        hash.Add(Icon);
        foreach (var a in Accounts)
            hash.Add(a);
        return hash.ToHashCode();
    }
}

public sealed record AccountCatalogSnapshot(
    ImmutableArray<AccountProviderState> Providers)
{
    public ImmutableArray<AccountProviderState> Providers { get; init; } = Providers.IsDefault ? [] : Providers;

    public static AccountCatalogSnapshot Empty { get; } = new([]);

    public bool Equals(AccountCatalogSnapshot? other) =>
        other is not null && Providers.SequenceEqual(other.Providers);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var p in Providers)
            hash.Add(p);
        return hash.ToHashCode();
    }
}

public sealed record AccountSessionAcquired(AccountSession Session);
public sealed record AccountSignInRequired(AccountProviderId ProviderId);
public sealed record AccountAccessDenied(AccountProviderId ProviderId, string Reason);
public sealed record AccountSignInCanceled(AccountProviderId ProviderId);
public sealed record AccountProviderUnavailable(AccountProviderId ProviderId);
public sealed record AccountAuthFailed(AccountProviderId ProviderId, string Reason);

public union AccountSessionResult(
    AccountSessionAcquired,
    AccountSignInRequired,
    AccountAccessDenied,
    AccountSignInCanceled,
    AccountProviderUnavailable,
    AccountAuthFailed);

public sealed record AccountSignedOut(AccountProviderId ProviderId, string AccountId);
public sealed record AccountNotFound(AccountProviderId ProviderId, string AccountId);

public union AccountSignOutResult(
    AccountSignedOut,
    AccountNotFound,
    AccountAccessDenied,
    AccountProviderUnavailable,
    AccountAuthFailed);

public interface IAccountProvider
{
    Observable<Unit> AccountsChanged => Observable.Empty<Unit>();

    /// <summary>Returns signed-in accounts without prompting the user.</summary>
    Task<ImmutableArray<AccountInfo>> GetAccountsAsync(CancellationToken cancellationToken = default);

    Task<AccountSessionResult> GetSessionAsync(
        AccountSessionOptions options,
        CancellationToken cancellationToken = default);

    Task<AccountSignOutResult> SignOutAsync(
        string accountId,
        CancellationToken cancellationToken = default);
}

public interface IAccounts
{
    ReadOnlyReactiveProperty<AccountCatalogSnapshot> Catalog { get; }

    Task<AccountSessionResult> GetSessionAsync(
        AccountProviderId providerId,
        AccountSessionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<AccountSignOutResult> SignOutAsync(
        AccountProviderId providerId,
        string accountId,
        CancellationToken cancellationToken = default);
}

public static class AccountsExtensions
{
    extension(IAccounts accounts)
    {
        public Task<AccountSessionResult> GetSessionAsync(
            AccountProviderId providerId,
            AccountSessionMode mode,
            string? reason = null,
            CancellationToken cancellationToken = default) =>
            accounts.GetSessionAsync(
                providerId,
                new AccountSessionOptions { Mode = mode, Reason = reason },
                cancellationToken);
    }
}
