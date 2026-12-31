using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Kernel.Extensibility;
using Noqaro.Kernel.Localization;
using R3;
using Zio;

namespace Noqaro.Kernel.Accounts;

public sealed record AccountAccessGrant(
    ExtensionId ExtensionId,
    AccountProviderId ProviderId,
    DateTimeOffset GrantedAt);

internal sealed record AccountGrantDocument(
    List<AccountGrantEntryDto> Grants);

internal sealed record AccountGrantEntryDto(
    string ExtensionId,
    string ProviderId,
    DateTimeOffset GrantedAt);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AccountGrantDocument))]
internal sealed partial class AccountGrantJsonContext : JsonSerializerContext;

public sealed partial class AccountGrantStore : IDisposable
{
    private readonly AppHome? _home;
    private readonly ILogger<AccountGrantStore> _logger;
    private readonly StateStore<ImmutableArray<AccountAccessGrant>> _store;
    private readonly AsyncLock _ioLock = new();

    public AccountGrantStore(
        AppHome? home,
        ILogger<AccountGrantStore> logger,
        ImmutableArray<AccountAccessGrant> initialGrants = default)
    {
        _home = home;
        _logger = logger;
        _store = new(initialGrants.IsDefault ? [] : initialGrants);
    }

    public static async Task<AccountGrantStore> CreateAsync(
        AppHome? home,
        ILogger<AccountGrantStore> logger,
        CancellationToken ct = default) =>
        new(home, logger, await LoadGrantsAsync(home, logger, ct).ConfigureAwait(false));

    public static async Task<ImmutableArray<AccountAccessGrant>> LoadGrantsAsync(
        AppHome? home,
        ILogger? logger = null,
        CancellationToken ct = default,
        Action<Exception>? onLoadError = null)
    {
        if (home is null)
            return [];

        var path = (UPath)"/" / AppHomeLayout.AccountGrantsFileName;
        try
        {
            if (!await home.State.FileExistsAsync(path, ct).ConfigureAwait(false))
                return [];

            await using var stream = await home.State.OpenFileAsync(path, FileMode.Open, FileAccess.Read, FileShare.Read, ct).ConfigureAwait(false);
            var doc = await JsonSerializer.DeserializeAsync(stream, AccountGrantJsonContext.Default.AccountGrantDocument, ct).ConfigureAwait(false);
            if (doc?.Grants is not { Count: > 0 })
                return [];

            var builder = ImmutableArray.CreateBuilder<AccountAccessGrant>(doc.Grants.Count);
            foreach (var dto in doc.Grants)
            {
                if (ExtensionId.TryParse(dto.ExtensionId, null, out var extId) &&
                    AccountProviderId.TryParse(dto.ProviderId, null, out var providerId))
                {
                    builder.Add(new AccountAccessGrant(extId, providerId, dto.GrantedAt));
                }
            }

            return builder.ToImmutable();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            if (logger is not null)
                LogLoadFailed(logger, ex);
            onLoadError?.Invoke(ex);
            return [];
        }
    }

    public ImmutableArray<AccountAccessGrant> Current => _store.Current;
    public ReadOnlyReactiveProperty<ImmutableArray<AccountAccessGrant>> Grants => _store.State;

    public IDisposable Subscribe(Action<ImmutableArray<AccountAccessGrant>> onChanged, bool emitCurrent = true) =>
        _store.Subscribe(onChanged, emitCurrent);

    public bool IsGranted(ExtensionId extensionId, AccountProviderId providerId)
    {
        foreach (var g in _store.Current)
        {
            if (g.ExtensionId == extensionId && g.ProviderId == providerId)
                return true;
        }

        return false;
    }

    public Task GrantAsync(ExtensionId extensionId, AccountProviderId providerId, CancellationToken ct = default)
    {
        var updated = _store.Update(current =>
        {
            foreach (var g in current)
            {
                if (g.ExtensionId == extensionId && g.ProviderId == providerId)
                    return current;
            }

            return current.Add(new AccountAccessGrant(extensionId, providerId, DateTimeOffset.UtcNow));
        });

        return PersistAsync(updated, ct);
    }

    public Task RevokeAsync(ExtensionId extensionId, AccountProviderId providerId, CancellationToken ct = default)
    {
        var updated = _store.Update(current =>
        {
            var next = current.RemoveAll(g => g.ExtensionId == extensionId && g.ProviderId == providerId);
            return next.Length == current.Length ? current : next;
        });

        return PersistAsync(updated, ct);
    }

    public Task RevokeAllForExtensionAsync(ExtensionId extensionId, CancellationToken ct = default)
    {
        var updated = _store.Update(current =>
        {
            var next = current.RemoveAll(g => g.ExtensionId == extensionId);
            return next.Length == current.Length ? current : next;
        });

        return PersistAsync(updated, ct);
    }

    private async Task PersistAsync(ImmutableArray<AccountAccessGrant> grants, CancellationToken ct)
    {
        if (_home is null)
            return;

        using (await _ioLock.AcquireAsync(ct).ConfigureAwait(false))
        {
            try
            {
                var path = (UPath)"/" / AppHomeLayout.AccountGrantsFileName;
                var doc = new AccountGrantDocument(
                    [.. grants.Select(g => new AccountGrantEntryDto(g.ExtensionId.Value, g.ProviderId.Value, g.GrantedAt))]);
                var json = JsonSerializer.Serialize(doc, AccountGrantJsonContext.Default.AccountGrantDocument);
                await AppHome.WriteTextAtomicallyAsync(_home.State, path, json, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSaveFailed(_logger, ex);
            }
        }
    }

    public void Dispose()
    {
        _store.Dispose();
        _ioLock.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load persisted account grants.")]
    private static partial void LogLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to persist account grants.")]
    private static partial void LogSaveFailed(ILogger logger, Exception ex);
}

public interface IAccountPrompts
{
    Task<bool> ConfirmExtensionAccessAsync(
        ExtensionId extensionId,
        string extensionDisplayName,
        AccountProviderId providerId,
        string providerDisplayName,
        string? reason,
        CancellationToken ct = default);
}

public sealed class NullAccountPrompts : IAccountPrompts
{
    private NullAccountPrompts() { }
    public static NullAccountPrompts Instance { get; } = new();

    public Task<bool> ConfirmExtensionAccessAsync(
        ExtensionId extensionId,
        string extensionDisplayName,
        AccountProviderId providerId,
        string providerDisplayName,
        string? reason,
        CancellationToken ct = default) => Task.FromResult(false);
}

public sealed partial class AccountService : IAccounts, IAsyncDisposable, IDisposable
{
    private readonly ContributionRegistry _contributions;
    private readonly AccountGrantStore _grants;
    private readonly IAccountPrompts _prompts;
    private readonly LocalizationService? _localization;
    private readonly Func<ExtensionId, string>? _resolveExtensionName;
    private readonly ILogger<AccountService> _logger;

    private readonly StateStore<AccountCatalogSnapshot> _catalog = new(AccountCatalogSnapshot.Empty);
    public ReadOnlyReactiveProperty<AccountCatalogSnapshot> Catalog => _catalog.State;
    private readonly Lock _activationLock = new();
    private readonly Lock _providerLock = new();
    private readonly Dictionary<AccountProviderId, IAccountProvider> _instances = [];
    private readonly Dictionary<AccountProviderId, IDisposable> _providerChangeSubs = [];
    private readonly Dictionary<AccountProviderId, ImmutableArray<AccountInfo>> _accountsByProvider = [];

    private readonly LifetimeDefinition _lifetime = new();
    private readonly Channel<AccountProviderId?> _refreshChannel;
    private readonly Task _refreshTask;
    private int _disposed;
    private int _resourcesReleased;

    public AccountService(
        ContributionRegistry contributions,
        AccountGrantStore grants,
        IAccountPrompts? prompts = null,
        LocalizationService? localization = null,
        Func<ExtensionId, string>? resolveExtensionName = null,
        ILogger<AccountService>? logger = null)
    {
        _contributions = contributions;
        _grants = grants;
        _prompts = prompts ?? NullAccountPrompts.Instance;
        _localization = localization;
        _resolveExtensionName = resolveExtensionName;
        _logger = logger ?? NullLogger<AccountService>.Instance;

        _refreshChannel = Channel.CreateUnbounded<AccountProviderId?>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _refreshTask = Task.Run(() => RunRefreshPumpAsync(_lifetime.Lifetime.Token));

        _contributions.Subscribe(OnContributionsChanged, emitCurrent: true).AttachTo(_lifetime.Lifetime);
        _localization?.Culture.Skip(1).Subscribe(_ => RebuildCatalog(_contributions.Current)).AttachTo(_lifetime.Lifetime);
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

    public Task RevokeAllForExtensionAsync(ExtensionId extensionId, CancellationToken cancellationToken = default) =>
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
            var providerName = ResolveLocalizedText(item.Descriptor.DisplayName);
            var approved = await _prompts.ConfirmExtensionAccessAsync(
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

        if (result.Value is AccountSessionAcquired)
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

        if (result.Value is AccountSignedOut)
            await RefreshProviderCoreAsync(providerId, ct).ConfigureAwait(false);

        return result;
    }

    private void OnContributionsChanged(ContributionSnapshot snapshot)
    {
        var activeIds = new HashSet<AccountProviderId>(snapshot.AccountProviders.Select(static p => p.Descriptor.Id));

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
            _refreshChannel.Writer.TryWrite(null);
    }

    private async Task RunRefreshPumpAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var providerId in _refreshChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                    break;

                try
                {
                    if (providerId is { } id)
                        await RefreshProviderCoreAsync(id, ct).ConfigureAwait(false);
                    else
                        await RefreshAllCoreAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogProviderRefreshFailed(_logger, "<pump>", ex);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            ReleaseResourcesAfterRefreshLoop();
        }
    }

    private async Task RefreshAllCoreAsync(CancellationToken ct)
    {
        var snapshot = _contributions.Current;
        foreach (var item in snapshot.AccountProviders)
            await RefreshProviderCoreAsync(item.Descriptor.Id, ct).ConfigureAwait(false);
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
                    var accounts = _accountsByProvider.TryGetValue(item.Descriptor.Id, out var cached) ? cached : [];
                    builder.Add(new AccountProviderState(
                        item.Descriptor.Id,
                        ResolveLocalizedText(item.Descriptor.DisplayName),
                        item.Descriptor.SupportsMultipleAccounts,
                        accounts,
                        item.Descriptor.Icon));
                }
            }

            return new AccountCatalogSnapshot(builder.MoveToImmutable());
        });
    }

    private IAccountProvider GetOrCreateProvider(AccountProviderContributionItem item)
    {
        lock (_providerLock)
        {
            if (_instances.TryGetValue(item.Descriptor.Id, out var existing))
                return existing;
        }

        lock (_activationLock)
        {
            lock (_providerLock)
            {
                if (_instances.TryGetValue(item.Descriptor.Id, out var existing))
                    return existing;
            }

            var created = _contributions.Activate(item.Factory);
            lock (_providerLock)
            {
                if (_instances.TryGetValue(item.Descriptor.Id, out var existing))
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

                var providerId = item.Descriptor.Id;
                _instances[providerId] = created;
                _providerChangeSubs[providerId] = created.AccountsChanged.Subscribe(_ =>
                {
                    if (Volatile.Read(ref _disposed) == 0)
                        _refreshChannel.Writer.TryWrite(providerId);
                });
                return created;
            }
        }
    }

    private string ResolveExtensionDisplayName(ExtensionId id) =>
        _resolveExtensionName?.Invoke(id) ?? id.Value;

    private string ResolveLocalizedText(ScopedLocalizationKey key) =>
        _localization is not null ? _localization[key] : (key.Key.IsInitialized ? key.Key.Value : string.Empty);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _refreshChannel.Writer.TryComplete();
        _lifetime.Dispose();
        await _refreshTask.ConfigureAwait(false);
        ReleaseResourcesAfterRefreshLoop();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _refreshChannel.Writer.TryComplete();
        _lifetime.Dispose();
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
