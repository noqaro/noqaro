using System.Collections.Immutable;
using R3;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Runtime;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Zio;

namespace Noqaro.Workbench.Accounts;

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
    private readonly SemaphoreSlim _ioGate = new(1, 1);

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
    public ReadOnlyReactiveProperty<ImmutableArray<AccountAccessGrant>> Grants => _store.Property;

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

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = (UPath)"/" / AppHomeLayout.AccountGrantsFileName;
            var doc = new AccountGrantDocument(
                [.. grants.Select(g => new AccountGrantEntryDto(g.ExtensionId.Value, g.ProviderId.Value, g.GrantedAt))]);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, AccountGrantJsonContext.Default.AccountGrantDocument);
            await using var stream = await _home.State.OpenFileAsync(path, FileMode.Create, FileAccess.Write, FileShare.None, ct).ConfigureAwait(false);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSaveFailed(_logger, ex);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public void Dispose()
    {
        _store.Dispose();
        _ioGate.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load persisted account grants.")]
    private static partial void LogLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to persist account grants.")]
    private static partial void LogSaveFailed(ILogger logger, Exception ex);
}
