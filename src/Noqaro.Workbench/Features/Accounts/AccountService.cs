using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Runtime;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Workbench.Accounts;

public sealed partial class AccountService : IAccounts, IExtensionLifecycleParticipant, IAsyncDisposable, IDisposable
{
    private readonly ContributionRegistry _contributions;
    private readonly AccountGrantStore _grants;
    private readonly IAccountConsentPort _consentPort;
    private readonly LocalizationService? _localization;
    private readonly ExtensionStateStore? _extensions;
    private readonly ILogger<AccountService> _logger;

    private readonly StateStore<AccountCatalogSnapshot> _catalog = new(AccountCatalogSnapshot.Empty);
    public ReadOnlyReactiveProperty<AccountCatalogSnapshot> Catalog => _catalog.Property;
    private readonly Lock _activationLock = new();
    private readonly Lock _providerLock = new();
    private readonly Dictionary<AccountProviderId, IAccountProvider> _instances = [];
    private readonly Dictionary<AccountProviderId, IDisposable> _providerChangeSubs = [];
    private readonly Dictionary<AccountProviderId, ImmutableArray<AccountInfo>> _accountsByProvider = [];

    private readonly CancellationTokenSource _disposeCts = new();
    private readonly ActorMailbox<AccountProviderId?> _refreshMailbox;
    private readonly IDisposable _contributionSub;
    private readonly IDisposable? _cultureSub;
    private int _disposed;
    private int _resourcesReleased;

    public AccountService(
        ContributionRegistry contributions,
        AccountGrantStore grants,
        IAccountConsentPort? consentPort = null,
        LocalizationService? localization = null,
        ExtensionStateStore? extensions = null,
        ILogger<AccountService>? logger = null)
    {
        _contributions = contributions;
        _grants = grants;
        _consentPort = consentPort ?? DenyAllAccountConsentPort.Instance;
        _localization = localization;
        _extensions = extensions;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AccountService>.Instance;

        _refreshMailbox = new ActorMailbox<AccountProviderId?>(
            HandleRefreshMessageAsync,
            onError: ex => LogProviderRefreshFailed(_logger, "<mailbox>", ex),
            onCompleted: ReleaseResourcesAfterRefreshLoop);
        _contributionSub = _contributions.Subscribe(OnContributionsChanged, emitCurrent: true);
        _cultureSub = _localization?.Culture.Skip(1).Subscribe(_ => RebuildCatalog(_contributions.Current));
    }

    public AccountCatalogSnapshot Current => _catalog.Current;

    public AccountGrantStore Grants => _grants;

    public IAccounts CreateScoped(ExtensionId callerId) => new ScopedAccounts(this, callerId);

    public Task<AccountSessionResult> GetSessionAsync(
        AccountProviderId providerId,
        AccountSessionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        GetSessionCoreAsync(HostContract.WorkbenchOwner, providerId, options ?? new AccountSessionOptions(), cancellationToken);

    public Task<AccountSignOutResult> SignOutAsync(
        AccountProviderId providerId,
        string accountId,
        CancellationToken cancellationToken = default) =>
        SignOutCoreAsync(HostContract.WorkbenchOwner, providerId, accountId, cancellationToken);

    public Task RefreshAllAsync(CancellationToken cancellationToken = default) => RefreshAllCoreAsync(cancellationToken);

    public Task RevokeGrantAsync(ExtensionId extensionId, AccountProviderId providerId) =>
        _grants.RevokeAsync(extensionId, providerId);

    public Task OnExtensionUninstalledAsync(ExtensionId extensionId, bool purgeData, CancellationToken cancellationToken = default) =>
        _grants.RevokeAllForExtensionAsync(extensionId, cancellationToken);

    private async Task<AccountSessionResult> GetSessionCoreAsync(
        ExtensionId callerId,
        AccountProviderId providerId,
        AccountSessionOptions options,
        CancellationToken ct)
    {
        if (!_contributions.Current.TryGetAccountProvider(providerId, out var item))
            return new AccountProviderUnavailable(providerId);

        if (callerId != HostContract.WorkbenchOwner && callerId != item.Owner && !_grants.IsGranted(callerId, providerId))
        {
            if (options.Mode == AccountSessionMode.Silent)
                return new AccountAccessDenied(providerId, "Extension access has not been granted.");

            var extName = ResolveExtensionDisplayName(callerId);
            var providerName = ResolveLocalizedText(item.Entry.DisplayName);
            var approved = await _consentPort.ConfirmExtensionAccessAsync(
                callerId,
                extName,
                providerId,
                providerName,
                options.Reason,
                ct).ConfigureAwait(false);

            if (!approved)
                return new AccountAccessDenied(providerId, "User denied account access.");

            await _grants.GrantAsync(callerId, providerId, ct).ConfigureAwait(false);
        }

        IAccountProvider provider;
        try
        {
            provider = GetOrCreateProvider(item);
        }
        catch (Exception ex)
        {
            LogProviderActivationFailed(_logger, providerId.Value, ex);
            return new AccountAuthFailed(providerId, ex.Message);
        }

        AccountSessionResult result;
        try
        {
            result = await provider.GetSessionAsync(options, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new AccountSignInCanceled(providerId);
        }
        catch (Exception ex)
        {
            LogProviderCallFailed(_logger, providerId.Value, ex);
            return new AccountAuthFailed(providerId, ex.Message);
        }

        if (result is AccountSessionAcquired)
            await RefreshProviderCoreAsync(providerId, ct).ConfigureAwait(false);

        return result;
    }

    private async Task<AccountSignOutResult> SignOutCoreAsync(
        ExtensionId callerId,
        AccountProviderId providerId,
        string accountId,
        CancellationToken ct)
    {
        if (!_contributions.Current.TryGetAccountProvider(providerId, out var item))
            return new AccountProviderUnavailable(providerId);

        if (callerId != HostContract.WorkbenchOwner && callerId != item.Owner && !_grants.IsGranted(callerId, providerId))
            return new AccountAccessDenied(providerId, "Extension access has not been granted.");

        IAccountProvider provider;
        try
        {
            provider = GetOrCreateProvider(item);
        }
        catch (Exception ex)
        {
            LogProviderActivationFailed(_logger, providerId.Value, ex);
            return new AccountAuthFailed(providerId, ex.Message);
        }

        AccountSignOutResult result;
        try
        {
            result = await provider.SignOutAsync(accountId, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogProviderCallFailed(_logger, providerId.Value, ex);
            return new AccountAuthFailed(providerId, ex.Message);
        }

        if (result is AccountSignedOut)
            await RefreshProviderCoreAsync(providerId, ct).ConfigureAwait(false);

        return result;
    }

    private void OnContributionsChanged(ContributionSnapshot snapshot)
    {
        var activeIds = new HashSet<AccountProviderId>(snapshot.AccountProviders.Select(static p => p.Entry.Id));

        List<IDisposable>? toDispose = null;
        lock (_providerLock)
        {
            foreach (var id in _instances.Keys.ToArray())
            {
                if (!activeIds.Contains(id))
                {
                    if (_providerChangeSubs.Remove(id, out var sub))
                    {
                        toDispose ??= [];
                        toDispose.Add(sub);
                    }
                    if (_instances.Remove(id, out var removed) && removed is IDisposable disposable)
                    {
                        toDispose ??= [];
                        toDispose.Add(disposable);
                    }
                    _accountsByProvider.Remove(id);
                }
            }
        }

        if (toDispose is not null)
        {
            foreach (var d in toDispose)
                d.Dispose();
        }

        RebuildCatalog(snapshot);

        if (snapshot.AccountProviders.Length > 0 && Volatile.Read(ref _disposed) == 0)
            _refreshMailbox.Post(null);
    }

    private Task HandleRefreshMessageAsync(AccountProviderId? providerId)
    {
        var ct = _disposeCts.Token;
        if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            return Task.CompletedTask;

        return providerId is { } id
            ? RefreshProviderCoreAsync(id, ct)
            : RefreshAllCoreAsync(ct);
    }

    private async Task RefreshAllCoreAsync(CancellationToken ct)
    {
        var snapshot = _contributions.Current;
        foreach (var item in snapshot.AccountProviders)
            await RefreshProviderCoreAsync(item.Entry.Id, ct).ConfigureAwait(false);
    }

    private async Task RefreshProviderCoreAsync(AccountProviderId providerId, CancellationToken ct)
    {
        var snapshot = _contributions.Current;
        if (!snapshot.TryGetAccountProvider(providerId, out var item))
            return;

        ImmutableArray<AccountInfo> accounts;
        try
        {
            var provider = GetOrCreateProvider(item);
            accounts = await provider.GetAccountsAsync(ct).ConfigureAwait(false);
            if (accounts.IsDefault)
                accounts = [];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            LogProviderRefreshFailed(_logger, providerId.Value, ex);
            return;
        }

        lock (_providerLock)
            _accountsByProvider[providerId] = accounts;

        RebuildCatalog(_contributions.Current);
    }

    private void RebuildCatalog(ContributionSnapshot _)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _catalog.Update(_ =>
        {
            var latestContributions = _contributions.Current;
            var builder = ImmutableArray.CreateBuilder<AccountProviderState>(latestContributions.AccountProviders.Length);
            lock (_providerLock)
            {
                foreach (var item in latestContributions.AccountProviders)
                {
                    var accounts = _accountsByProvider.TryGetValue(item.Entry.Id, out var cached) ? cached : [];
                    builder.Add(new AccountProviderState(
                        item.Entry.Id,
                        ResolveLocalizedText(item.Entry.DisplayName),
                        item.Entry.SupportsMultipleAccounts,
                        accounts,
                        item.Entry.Icon));
                }
            }

            return new AccountCatalogSnapshot(builder.MoveToImmutable());
        });
    }

    private IAccountProvider GetOrCreateProvider(AccountProviderContributionItem item)
    {
        lock (_providerLock)
        {
            if (_instances.TryGetValue(item.Entry.Id, out var existing))
                return existing;
        }

        lock (_activationLock)
        {
            lock (_providerLock)
            {
                if (_instances.TryGetValue(item.Entry.Id, out var existing))
                    return existing;
            }

            var created = _contributions.Activate(item.Factory);
            lock (_providerLock)
            {
                if (_instances.TryGetValue(item.Entry.Id, out var existing))
                {
                    if (!ReferenceEquals(created, existing) && created is IDisposable duplicate)
                        duplicate.Dispose();
                    return existing;
                }

                if (Volatile.Read(ref _disposed) != 0)
                {
                    if (created is IDisposable orphan)
                        orphan.Dispose();
                    throw new ObjectDisposedException(nameof(AccountService));
                }

                var providerId = item.Entry.Id;
                _instances[providerId] = created;
                _providerChangeSubs[providerId] = created.AccountsChanged.Subscribe(_ =>
                {
                    if (Volatile.Read(ref _disposed) == 0)
                        _refreshMailbox.Post(providerId);
                });
                return created;
            }
        }
    }

    private string ResolveExtensionDisplayName(ExtensionId id) =>
        _extensions is not null && _localization is not null
            ? _extensions.ResolveDisplayName(id, _localization)
            : (_extensions?.TryGetDisplayNameKey(id) is { } key ? ResolveLocalizedText(key) : id.Value);

    private string ResolveLocalizedText(ScopedLocalizationKey key) =>
        _localization is not null ? _localization[key] : (key.Key.IsInitialized ? key.Key.Value : string.Empty);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _cultureSub?.Dispose();
        _contributionSub.Dispose();
        _disposeCts.Cancel();
        await _refreshMailbox.DisposeAsync().ConfigureAwait(false);
        ReleaseResourcesAfterRefreshLoop();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _cultureSub?.Dispose();
        _contributionSub.Dispose();
        _disposeCts.Cancel();
        _refreshMailbox.Complete();
    }

    private void ReleaseResourcesAfterRefreshLoop()
    {
        if (Interlocked.Exchange(ref _resourcesReleased, 1) != 0)
            return;

        List<IDisposable> toDispose = [];
        lock (_providerLock)
        {
            foreach (var sub in _providerChangeSubs.Values)
                toDispose.Add(sub);
            _providerChangeSubs.Clear();
            foreach (var instance in _instances.Values)
            {
                if (instance is IDisposable d)
                    toDispose.Add(d);
            }
            _instances.Clear();
            _accountsByProvider.Clear();
        }

        foreach (var disposable in toDispose)
            disposable.Dispose();

        _catalog.Dispose();
        _disposeCts.Dispose();
    }

    private sealed class ScopedAccounts(AccountService inner, ExtensionId callerId) : IAccounts
    {
        public ReadOnlyReactiveProperty<AccountCatalogSnapshot> Catalog => inner.Catalog;

        public Task<AccountSessionResult> GetSessionAsync(
            AccountProviderId providerId,
            AccountSessionOptions? options = null,
            CancellationToken cancellationToken = default) =>
            inner.GetSessionCoreAsync(callerId, providerId, options ?? new AccountSessionOptions(), cancellationToken);

        public Task<AccountSignOutResult> SignOutAsync(
            AccountProviderId providerId,
            string accountId,
            CancellationToken cancellationToken = default) =>
            inner.SignOutCoreAsync(callerId, providerId, accountId, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to activate account provider '{ProviderId}'.")]
    private static partial void LogProviderActivationFailed(ILogger logger, string providerId, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account provider '{ProviderId}' operation failed.")]
    private static partial void LogProviderCallFailed(ILogger logger, string providerId, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to refresh accounts for provider '{ProviderId}'.")]
    private static partial void LogProviderRefreshFailed(ILogger logger, string providerId, Exception ex);
}
