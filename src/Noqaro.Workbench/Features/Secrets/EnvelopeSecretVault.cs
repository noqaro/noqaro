using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Noqaro.Extensibility;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Runtime;
using R3;
using Zio;
using static Noqaro.Workbench.Secrets.VaultCryptoEngine;

namespace Noqaro.Workbench.Secrets;

public readonly record struct VaultStartupState(
    bool HasHeader,
    string AntiPhishingPhrase,
    bool PinPersistent);

public sealed class EnvelopeSecretVault : IExtensionLifecycleParticipant, IDisposable
{
    private static readonly UPath VaultDataDirectory = VaultFormatSpec.VaultDirectory;
    private static readonly UPath VaultHeaderPath = VaultFormatSpec.VaultHeaderPath;
    private static readonly UPath PinEnvelopePath = VaultFormatSpec.PinEnvelopePath;

    private readonly AppHome _home;
    private readonly ISecretPromptPort _promptPort;
    private readonly Func<ExtensionId, string>? _resolveDisplayName;
    private readonly TimeProvider _time;
    private readonly int _kdfIterations;

    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly SemaphoreSlim _unlockGate = new(1, 1);
    private readonly Lock _sessionLock = new();
    private readonly Lock _subscribersLock = new();
    private readonly Dictionary<ExtensionId, List<Action<SecretChangedEvent>>> _subscribers = [];

    private readonly SynchronizedReactiveProperty<SecretVaultState> _state;
    private readonly Subject<Unit> _vaultChanged = new();
    private readonly IDisposable? _timeoutSub;

    private byte[]? _maskedRootKey;
    private byte[]? _sessionMask;
    private PinEnvelopeRecord? _sessionPinEnvelope;
    private string _antiPhishingPhrase;
    private VaultAutoLockTimeout _autoLockTimeout;
    private ITimer? _idleTimer;
    private int _disposed;
    private volatile bool _pinPersistent;

    public EnvelopeSecretVault(
        AppHome home,
        ISecretPromptPort? promptPort = null,
        Func<ExtensionId, string>? resolveDisplayName = null,
        ISettings? settings = null,
        Setting<VaultAutoLockTimeout>? autoLockSetting = null,
        TimeProvider? timeProvider = null,
        int kdfIterations = VaultFormatSpec.DefaultKdfIterations,
        VaultStartupState initialState = default)
    {
        _home = home;
        _promptPort = promptPort ?? CancelAllSecretPromptPort.Instance;
        _resolveDisplayName = resolveDisplayName;
        _time = timeProvider ?? TimeProvider.System;
        _kdfIterations = Math.Max(1, kdfIterations);

        _pinPersistent = initialState.PinPersistent;
        _antiPhishingPhrase = initialState.AntiPhishingPhrase ?? string.Empty;
        _state = new SynchronizedReactiveProperty<SecretVaultState>(
            initialState.HasHeader ? SecretVaultState.Locked : SecretVaultState.Uninitialized);

        if (settings is not null && autoLockSetting is not null)
        {
            _autoLockTimeout = settings.Get(autoLockSetting);
            _timeoutSub = settings.Observe(autoLockSetting).Subscribe(timeout =>
            {
                lock (_sessionLock)
                {
                    _autoLockTimeout = timeout;
                    RescheduleIdleTimerLocked();
                }
            });
        }
    }

    public static async Task<EnvelopeSecretVault> CreateAsync(
        AppHome home,
        ISecretPromptPort? promptPort = null,
        Func<ExtensionId, string>? resolveDisplayName = null,
        ISettings? settings = null,
        Setting<VaultAutoLockTimeout>? autoLockSetting = null,
        TimeProvider? timeProvider = null,
        int kdfIterations = VaultFormatSpec.DefaultKdfIterations,
        CancellationToken cancellationToken = default)
    {
        var initialState = await LoadStartupStateAsync(home, cancellationToken).ConfigureAwait(false);
        return new EnvelopeSecretVault(
            home,
            promptPort,
            resolveDisplayName,
            settings,
            autoLockSetting,
            timeProvider,
            kdfIterations,
            initialState);
    }

    public static async Task<VaultStartupState> LoadStartupStateAsync(
        AppHome home,
        CancellationToken cancellationToken = default)
    {
        var pinPersistent = await home.State.FileExistsAsync(PinEnvelopePath, cancellationToken).ConfigureAwait(false);
        var hasHeader = await home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false);
        var antiPhishingPhrase = string.Empty;
        if (hasHeader)
        {
            try
            {
                var bytes = await AppHome.ReadBytesAsync(home.Data, VaultHeaderPath, cancellationToken).ConfigureAwait(false);
                var header = JsonSerializer.Deserialize<VaultHeaderRecord>(bytes, JsonOptions);
                antiPhishingPhrase = header?.AntiPhishingPhrase ?? string.Empty;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }
        }

        return new VaultStartupState(hasHeader, antiPhishingPhrase, pinPersistent);
    }

    public ReadOnlyReactiveProperty<SecretVaultState> State => _state;

    public Observable<Unit> VaultChanged => _vaultChanged;

    public string AntiPhishingPhrase
    {
        get
        {
            lock (_sessionLock)
                return _antiPhishingPhrase;
        }
    }

    public bool IsPinConfigured
    {
        get
        {
            lock (_sessionLock)
            {
                if (_sessionPinEnvelope is not null)
                    return true;
            }

            return _pinPersistent;
        }
    }

    public bool IsPinPersistent => _pinPersistent;

    public async Task<SecretReadResult> GetForExtensionAsync(
        ExtensionId extensionId,
        SecretKey key,
        SecretAccessMode mode = SecretAccessMode.Interactive,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
            return new SecretNotFound(key);

        if (!await EnsureUnlockedAsync(ResolveExtensionDisplayName(extensionId), mode, createIfUninitialized: false, cancellationToken).ConfigureAwait(false))
            return SecretVaultLocked.Instance;

        var entry = await TryReadEntryAsync(extensionId, key, cancellationToken).ConfigureAwait(false);
        if (entry is null)
            return new SecretNotFound(key);

        using var rootKey = TryUnmaskRootKey();
        if (rootKey is null)
            return SecretVaultLocked.Instance;

        TouchActivity();
        using var dek = new SensitiveBuffer(DeriveEntryKey(rootKey.Bytes, extensionId, key));
        var plaintext = DecryptAesGcm(
            dek.Bytes,
            Convert.FromBase64String(entry.NonceBase64),
            Convert.FromBase64String(entry.TagBase64),
            Convert.FromBase64String(entry.CiphertextBase64),
            VaultFormatSpec.BuildSecretDekInfo(extensionId, key));
        try
        {
            return new SecretValue(Encoding.UTF8.GetString(plaintext), entry.Metadata);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public async Task<SecretMetadataResult> GetMetadataAsync(
        ExtensionId extensionId,
        SecretKey key,
        SecretAccessMode mode = SecretAccessMode.Interactive,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
            return new SecretNotFound(key);

        if (!await EnsureUnlockedAsync(ResolveExtensionDisplayName(extensionId), mode, createIfUninitialized: false, cancellationToken).ConfigureAwait(false))
            return SecretVaultLocked.Instance;

        var entry = await TryReadEntryAsync(extensionId, key, cancellationToken).ConfigureAwait(false);
        return entry is null
            ? new SecretNotFound(key)
            : new SecretMetadataFound(entry.Metadata);
    }

    public async Task<SecretWriteResult> SetForExtensionAsync(
        ExtensionId extensionId,
        SecretKey key,
        string plaintext,
        SecretOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        cancellationToken.ThrowIfCancellationRequested();

        if (!await EnsureUnlockedAsync(ResolveExtensionDisplayName(extensionId), SecretAccessMode.Interactive, createIfUninitialized: true, cancellationToken).ConfigureAwait(false))
            return SecretVaultLocked.Instance;

        var stored = await WriteEntryCoreAsync(extensionId, key, plaintext, options, cancellationToken).ConfigureAwait(false);
        if (stored is null)
            return SecretVaultLocked.Instance;

        NotifySubscribers(extensionId, new SecretChangedEvent(key, stored.Value.WasExisting ? SecretChangeKind.Rotated : SecretChangeKind.Written));
        _vaultChanged.OnNext(Unit.Default);
        return new SecretStored(stored.Value.Entry.Metadata);
    }

    public async Task<SecretPromptResult> PromptAndStoreForExtensionAsync(
        ExtensionId extensionId,
        SecretKey key,
        SecretPromptRequest prompt,
        SecretOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        cancellationToken.ThrowIfCancellationRequested();

        var extName = ResolveExtensionDisplayName(extensionId);
        if (!await EnsureUnlockedAsync(extName, SecretAccessMode.Interactive, createIfUninitialized: true, cancellationToken).ConfigureAwait(false))
            return SecretVaultLocked.Instance;

        var value = await _promptPort.PromptSecretAsync(
            new SecretInputPromptContext(extensionId, extName, key, prompt, AntiPhishingPhrase),
            cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrEmpty(value))
            return SecretPromptCanceled.Instance;

        var stored = await WriteEntryCoreAsync(extensionId, key, value, options, cancellationToken).ConfigureAwait(false);
        if (stored is null)
            return SecretVaultLocked.Instance;

        NotifySubscribers(extensionId, new SecretChangedEvent(key, stored.Value.WasExisting ? SecretChangeKind.Rotated : SecretChangeKind.Written));
        _vaultChanged.OnNext(Unit.Default);
        return new SecretStored(stored.Value.Entry.Metadata);
    }

    public async Task<SecretDeleteResult> DeleteAsync(
        ExtensionId extensionId,
        SecretKey key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
            return new SecretNotFound(key);

        if (!await EnsureUnlockedAsync(ResolveExtensionDisplayName(extensionId), SecretAccessMode.Interactive, createIfUninitialized: false, cancellationToken).ConfigureAwait(false))
            return SecretVaultLocked.Instance;

        var deleted = await DeleteCoreAsync(extensionId, key, cancellationToken).ConfigureAwait(false);
        if (deleted is null)
            return SecretVaultLocked.Instance;

        if (!deleted.Value)
            return new SecretNotFound(key);

        NotifySubscribers(extensionId, new SecretChangedEvent(key, SecretChangeKind.Deleted));
        _vaultChanged.OnNext(Unit.Default);
        return SecretDeleted.Instance;
    }

    public async Task<SecretListResult> ListAsync(
        ExtensionId extensionId,
        SecretAccessMode mode = SecretAccessMode.Interactive,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
            return new SecretsListed([]);

        if (!await EnsureUnlockedAsync(ResolveExtensionDisplayName(extensionId), mode, createIfUninitialized: false, cancellationToken).ConfigureAwait(false))
            return SecretVaultLocked.Instance;

        return await RunIoAsync(async ct =>
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return (SecretListResult)SecretVaultLocked.Instance;

            TouchActivity();
            var catalog = await LoadCatalogLockedAsync(extensionId, rootKey.Bytes, ct).ConfigureAwait(false);
            if (catalog is null || catalog.Entries.Count == 0)
                return new SecretsListed([]);

            ImmutableArray<SecretMetadata> items = [.. catalog.Entries.Values.Select(static e => e.Metadata)];
            return new SecretsListed(items);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> InitializeWithMasterPasswordAsync(
        string masterPassword,
        string antiPhishingPhrase,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(masterPassword) || !VaultFormatSpec.IsValidAntiPhishingPhrase(antiPhishingPhrase))
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        var normalizedPhrase = antiPhishingPhrase.Trim();

        return await RunIoAsync(async ct =>
        {
            if (await _home.Data.FileExistsAsync(VaultHeaderPath, ct).ConfigureAwait(false))
                return false;

            using var rootKey = new SensitiveBuffer(RandomNumberGenerator.GetBytes(KeyBytes));
            var header = WrapRootKey(rootKey.Bytes, masterPassword, VaultFormatSpec.VaultHeaderAad, _kdfIterations, normalizedPhrase);
            await SaveHeaderLockedAsync(header, ct).ConfigureAwait(false);

            lock (_sessionLock)
                _antiPhishingPhrase = normalizedPhrase;

            InstallUnlockedRootKey(rootKey.Bytes);
            _vaultChanged.OnNext(Unit.Default);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptAndInitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
            return _state.Value == SecretVaultState.Unlocked;

        var created = await _promptPort.PromptCreateMasterPasswordAsync(cancellationToken).ConfigureAwait(false);
        if (created is null)
            return false;

        return await InitializeWithMasterPasswordAsync(created.Value.MasterPassword, created.Value.AntiPhishingPhrase, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptUnlockAsync(
        string? requestingExtensionDisplayName = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
            return false;

        if (_state.Value == SecretVaultState.Unlocked)
            return true;

        return await EnsureUnlockedAsync(requestingExtensionDisplayName, SecretAccessMode.Interactive, createIfUninitialized: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptChangeMasterPasswordAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.Value != SecretVaultState.Unlocked)
            return false;

        var change = await _promptPort.PromptChangeMasterPasswordAsync(
            AntiPhishingPhrase,
            VerifyMasterPasswordAsync,
            cancellationToken).ConfigureAwait(false);
        if (change is null)
            return false;

        return await ChangeMasterPasswordAsync(change.Value.CurrentPassword, change.Value.NewPassword, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptSetPinAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.Value != SecretVaultState.Unlocked)
            return false;

        var pinResult = await _promptPort.PromptSetPinAsync(
            AntiPhishingPhrase,
            IsPinPersistent,
            cancellationToken).ConfigureAwait(false);
        if (pinResult is null)
            return false;

        return await SetPinAsync(pinResult.Value.Pin, pinResult.Value.PersistAcrossRestarts, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptEditAntiPhishingPhraseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.Value != SecretVaultState.Unlocked)
            return false;

        var updated = await _promptPort.PromptEditAntiPhishingPhraseAsync(AntiPhishingPhrase, cancellationToken).ConfigureAwait(false);
        if (updated is null)
            return false;

        return await UpdateAntiPhishingPhraseAsync(updated, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VaultUnlockAttemptResult> TryUnlockAsync(
        VaultUnlockAttempt attempt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrEmpty(attempt.Value))
            return attempt.UsedPin ? new VaultWrongPin(await GetRemainingPinAttemptsAsync(cancellationToken).ConfigureAwait(false)) : VaultWrongMasterPassword.Instance;

        return await RunIoAsync(async ct =>
        {
            if (!await _home.Data.FileExistsAsync(VaultHeaderPath, ct).ConfigureAwait(false))
                return (VaultUnlockAttemptResult)VaultWrongMasterPassword.Instance;

            if (attempt.UsedPin)
                return await TryUnlockWithPinLockedAsync(attempt.Value, ct).ConfigureAwait(false);

            var header = await LoadHeaderLockedAsync(ct).ConfigureAwait(false);
            if (header is null || !TryUnwrapRootKey(header, attempt.Value, VaultFormatSpec.VaultHeaderAad, out var rootKeyBytes))
                return VaultWrongMasterPassword.Instance;

            using var rootKey = new SensitiveBuffer(rootKeyBytes);
            lock (_sessionLock)
                _antiPhishingPhrase = header.AntiPhishingPhrase;

            InstallUnlockedRootKey(rootKey.Bytes);
            await ResetPinFailedAttemptsLockedAsync(ct).ConfigureAwait(false);
            _vaultChanged.OnNext(Unit.Default);
            return VaultUnlocked.Instance;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> VerifyMasterPasswordAsync(
        string masterPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(masterPassword))
            return false;

        return await RunIoAsync(async ct =>
        {
            var header = await LoadHeaderLockedAsync(ct).ConfigureAwait(false);
            if (header is null || !TryUnwrapRootKey(header, masterPassword, VaultFormatSpec.VaultHeaderAad, out var rootKeyBytes))
                return false;

            CryptographicOperations.ZeroMemory(rootKeyBytes);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> ChangeMasterPasswordAsync(
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(currentPassword) || string.IsNullOrEmpty(newPassword))
            return false;

        return await RunIoAsync(async ct =>
        {
            var header = await LoadHeaderLockedAsync(ct).ConfigureAwait(false);
            if (header is null || !TryUnwrapRootKey(header, currentPassword, VaultFormatSpec.VaultHeaderAad, out var rootKeyBytes))
                return false;

            using var rootKey = new SensitiveBuffer(rootKeyBytes);
            var updatedHeader = WrapRootKey(
                rootKey.Bytes,
                newPassword,
                VaultFormatSpec.VaultHeaderAad,
                _kdfIterations,
                header.AntiPhishingPhrase);
            await SaveHeaderLockedAsync(updatedHeader, ct).ConfigureAwait(false);

            InstallUnlockedRootKey(rootKey.Bytes);
            _vaultChanged.OnNext(Unit.Default);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UpdateAntiPhishingPhraseAsync(
        string newPhrase,
        CancellationToken cancellationToken = default)
    {
        if (!VaultFormatSpec.IsValidAntiPhishingPhrase(newPhrase))
            return false;

        var normalized = newPhrase.Trim();
        return await RunIoAsync(async ct =>
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return false;

            var header = await LoadHeaderLockedAsync(ct).ConfigureAwait(false);
            if (header is null)
                return false;

            var updated = header with { AntiPhishingPhrase = normalized };
            await SaveHeaderLockedAsync(updated, ct).ConfigureAwait(false);

            lock (_sessionLock)
                _antiPhishingPhrase = normalized;

            TouchActivity();
            _vaultChanged.OnNext(Unit.Default);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SetPinAsync(
        string pin,
        bool persistAcrossRestarts,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(pin) || pin.Length < VaultFormatSpec.MinPinLength || pin.Length > VaultFormatSpec.MaxPinLength)
            return false;

        return await RunIoAsync(async ct =>
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return false;

            TouchActivity();
            var envelope = WrapPinRootKey(rootKey.Bytes, pin, _kdfIterations);
            if (persistAcrossRestarts)
            {
                await SavePinEnvelopeLockedAsync(envelope, ct).ConfigureAwait(false);
                lock (_sessionLock)
                    _sessionPinEnvelope = null;
            }
            else
            {
                await DeletePinEnvelopeAsync(ct).ConfigureAwait(false);

                lock (_sessionLock)
                    _sessionPinEnvelope = envelope;
            }

            _vaultChanged.OnNext(Unit.Default);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SetPinPersistenceAsync(
        bool persistAcrossRestarts,
        CancellationToken cancellationToken = default)
    {
        return await RunIoAsync(async ct =>
        {
            var (envelope, currentlyPersistent) = await LoadPinEnvelopeLockedAsync(ct).ConfigureAwait(false);
            if (envelope is null)
                return false;

            if (currentlyPersistent == persistAcrossRestarts)
                return true;

            if (persistAcrossRestarts)
            {
                await SavePinEnvelopeLockedAsync(envelope, ct).ConfigureAwait(false);
                lock (_sessionLock)
                    _sessionPinEnvelope = null;
            }
            else
            {
                lock (_sessionLock)
                    _sessionPinEnvelope = envelope;

                await DeletePinEnvelopeAsync(ct).ConfigureAwait(false);
            }

            _vaultChanged.OnNext(Unit.Default);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemovePinAsync(CancellationToken cancellationToken = default)
    {
        await RunIoAsync(async ct =>
        {
            lock (_sessionLock)
                _sessionPinEnvelope = null;

            await DeletePinEnvelopeAsync(ct).ConfigureAwait(false);

            _vaultChanged.OnNext(Unit.Default);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public void Lock()
    {
        var changed = false;
        lock (_sessionLock)
        {
            if (_maskedRootKey is not null)
            {
                ClearUnlockedRootKeyLocked();
                _state.Value = SecretVaultState.Locked;
                changed = true;
            }
        }

        if (changed)
            _vaultChanged.OnNext(Unit.Default);
    }

    public async Task ResetVaultAsync(CancellationToken cancellationToken = default)
    {
        await RunIoAsync(async ct =>
        {
            lock (_sessionLock)
            {
                ClearUnlockedRootKeyLocked();
                _sessionPinEnvelope = null;
                _antiPhishingPhrase = string.Empty;
            }

            await AppHome.DeleteIfExistsAsync(_home.Data, VaultDataDirectory, recursive: true, ct).ConfigureAwait(false);
            await DeletePinEnvelopeAsync(ct).ConfigureAwait(false);

            _state.Value = SecretVaultState.Uninitialized;
            _vaultChanged.OnNext(Unit.Default);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImmutableArray<StoredSecretAuditItem>> ListAllForAuditAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.Value != SecretVaultState.Unlocked || !await _home.Data.DirectoryExistsAsync(VaultDataDirectory, cancellationToken).ConfigureAwait(false))
            return [];

        return await RunIoAsync<ImmutableArray<StoredSecretAuditItem>>(async ct =>
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return [];

            TouchActivity();
            using var catalogKey = new SensitiveBuffer(DeriveCatalogKey(rootKey.Bytes));
            var builder = ImmutableArray.CreateBuilder<StoredSecretAuditItem>();

            await foreach (var file in _home.Data.EnumerateFilesAsync(VaultDataDirectory, $"{VaultFormatSpec.CatalogFilePrefix}*{VaultFormatSpec.CatalogFileExtension}", ct).ConfigureAwait(false))
            {
                SecretCatalogFile? catalog;
                try
                {
                    catalog = await LoadCatalogByPathLockedAsync(file, catalogKey.Bytes, ct).ConfigureAwait(false);
                }
                catch (CryptographicException)
                {
                    continue;
                }

                if (catalog is null || string.IsNullOrWhiteSpace(catalog.ExtensionId))
                    continue;

                if (!ExtensionId.TryParse(catalog.ExtensionId, null, out var extId))
                    continue;

                var extName = ResolveExtensionDisplayName(extId);
                foreach (var entry in catalog.Entries.Values)
                    builder.Add(new StoredSecretAuditItem(extId, extName, entry.Metadata));
            }

            return [.. builder
                .OrderBy(static i => i.ExtensionDisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static i => i.Metadata.DisplayName ?? i.Metadata.Key.LocalName, StringComparer.OrdinalIgnoreCase)];
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteForAuditAsync(
        ExtensionId extensionId,
        SecretKey key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var deleted = await DeleteCoreAsync(extensionId, key, cancellationToken).ConfigureAwait(false);
        if (deleted is not true)
            return false;

        NotifySubscribers(extensionId, new SecretChangedEvent(key, SecretChangeKind.Deleted));
        _vaultChanged.OnNext(Unit.Default);
        return true;
    }

    public async Task PurgeExtensionAsync(ExtensionId extensionId, CancellationToken cancellationToken = default)
    {
        await RunIoAsync(async ct =>
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return false;

            var path = ComputeBlindCatalogPath(extensionId, rootKey.Bytes);
            if (await _home.Data.FileExistsAsync(path, ct).ConfigureAwait(false))
            {
                await _home.Data.DeleteFileAsync(path, ct).ConfigureAwait(false);
                _vaultChanged.OnNext(Unit.Default);
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task OnExtensionUninstalledAsync(ExtensionId extensionId, CancellationToken cancellationToken = default) =>
        PurgeExtensionAsync(extensionId, cancellationToken);

    public IDisposable Subscribe(ExtensionId extensionId, Action<SecretChangedEvent> onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        lock (_subscribersLock)
        {
            if (!_subscribers.TryGetValue(extensionId, out var list))
            {
                list = [];
                _subscribers[extensionId] = list;
            }

            list.Add(onChanged);
        }

        return new Subscription(this, extensionId, onChanged);
    }

    private async Task<bool> EnsureUnlockedAsync(
        string? requestingExtensionDisplayName,
        SecretAccessMode mode,
        bool createIfUninitialized,
        CancellationToken cancellationToken)
    {
        if (_state.Value == SecretVaultState.Unlocked)
            return true;

        if (mode == SecretAccessMode.Silent)
            return false;

        await _unlockGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_state.Value == SecretVaultState.Unlocked)
                return true;

            if (!await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
                return createIfUninitialized && await PromptAndInitializeAsync(cancellationToken).ConfigureAwait(false);

            var remaining = await GetRemainingPinAttemptsAsync(cancellationToken).ConfigureAwait(false);
            var context = new VaultUnlockContext(
                requestingExtensionDisplayName,
                AntiPhishingPhrase,
                CanUsePin: IsPinConfigured && remaining > 0,
                RemainingPinAttempts: remaining);

            return await _promptPort.PromptUnlockVaultAsync(
                context,
                TryUnlockAsync,
                async ct =>
                {
                    await ResetVaultAsync(ct).ConfigureAwait(false);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _unlockGate.Release();
        }
    }

    private async Task<VaultUnlockAttemptResult> TryUnlockWithPinLockedAsync(string pin, CancellationToken ct)
    {
        var (envelope, isPersistent) = await LoadPinEnvelopeLockedAsync(ct).ConfigureAwait(false);
        if (envelope is null)
            return VaultPinRevoked.Instance;

        if (TryUnwrapPinRootKey(envelope, pin, out var rootKeyBytes))
        {
            using var rootKey = new SensitiveBuffer(rootKeyBytes);
            var header = await LoadHeaderLockedAsync(ct).ConfigureAwait(false);
            if (header is not null)
            {
                lock (_sessionLock)
                    _antiPhishingPhrase = header.AntiPhishingPhrase;
            }

            InstallUnlockedRootKey(rootKey.Bytes);
            await ResetPinFailedAttemptsLockedAsync(ct).ConfigureAwait(false);
            _vaultChanged.OnNext(Unit.Default);
            return VaultUnlocked.Instance;
        }

        var nextFailures = envelope.FailedAttempts + 1;
        if (nextFailures >= VaultFormatSpec.MaxPinFailedAttempts)
        {
            lock (_sessionLock)
                _sessionPinEnvelope = null;

            await DeletePinEnvelopeAsync(ct).ConfigureAwait(false);

            _vaultChanged.OnNext(Unit.Default);
            return VaultPinRevoked.Instance;
        }

        var updated = envelope with { FailedAttempts = nextFailures };
        if (isPersistent)
            await SavePinEnvelopeLockedAsync(updated, ct).ConfigureAwait(false);
        else
        {
            lock (_sessionLock)
                _sessionPinEnvelope = updated;
        }

        return new VaultWrongPin(VaultFormatSpec.MaxPinFailedAttempts - nextFailures);
    }

    private async Task ResetPinFailedAttemptsLockedAsync(CancellationToken ct)
    {
        PinEnvelopeRecord? mem;
        lock (_sessionLock)
            mem = _sessionPinEnvelope;

        if (mem is { FailedAttempts: > 0 })
        {
            lock (_sessionLock)
                _sessionPinEnvelope = mem with { FailedAttempts = 0 };
        }

        if (await _home.State.FileExistsAsync(PinEnvelopePath, ct).ConfigureAwait(false))
        {
            var disk = await LoadDiskPinEnvelopeLockedAsync(ct).ConfigureAwait(false);
            if (disk is { FailedAttempts: > 0 })
                await SavePinEnvelopeLockedAsync(disk with { FailedAttempts = 0 }, ct).ConfigureAwait(false);
        }
    }

    private async Task<int> GetRemainingPinAttemptsAsync(CancellationToken ct)
    {
        PinEnvelopeRecord? envelope;
        lock (_sessionLock)
            envelope = _sessionPinEnvelope;

        if (envelope is null && await _home.State.FileExistsAsync(PinEnvelopePath, ct).ConfigureAwait(false))
        {
            try
            {
                var bytes = await AppHome.ReadBytesAsync(_home.State, PinEnvelopePath, ct).ConfigureAwait(false);
                envelope = JsonSerializer.Deserialize<PinEnvelopeRecord>(bytes, JsonOptions);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                envelope = null;
            }
        }

        return envelope is null
            ? 0
            : Math.Max(0, VaultFormatSpec.MaxPinFailedAttempts - envelope.FailedAttempts);
    }

    private async Task<StoredSecretEntry?> TryReadEntryAsync(ExtensionId extensionId, SecretKey key, CancellationToken cancellationToken)
    {
        return await RunIoAsync(async ct =>
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return null;

            TouchActivity();
            var catalog = await LoadCatalogLockedAsync(extensionId, rootKey.Bytes, ct).ConfigureAwait(false);
            return catalog is not null && catalog.Entries.TryGetValue(key.LocalName, out var entry) ? entry : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(StoredSecretEntry Entry, bool WasExisting)?> WriteEntryCoreAsync(
        ExtensionId extensionId,
        SecretKey key,
        string plaintext,
        SecretOptions? options,
        CancellationToken cancellationToken)
    {
        return await RunIoAsync(async ct =>
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return ((StoredSecretEntry, bool)?)null;

            TouchActivity();
            var catalog = await LoadCatalogLockedAsync(extensionId, rootKey.Bytes, ct).ConfigureAwait(false)
                          ?? new SecretCatalogFile { ExtensionId = extensionId.Value };
            catalog.ExtensionId = extensionId.Value;

            var wasExisting = catalog.Entries.TryGetValue(key.LocalName, out var existing);
            var now = _time.GetUtcNow();
            var metadata = new SecretMetadata(
                key,
                options?.DisplayName ?? existing?.Metadata.DisplayName,
                existing?.Metadata.CreatedAt ?? now,
                now);

            var plainBytes = Encoding.UTF8.GetBytes(plaintext);
            try
            {
                using var dek = new SensitiveBuffer(DeriveEntryKey(rootKey.Bytes, extensionId, key));
                var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
                var tag = new byte[TagBytes];
                var ciphertext = new byte[plainBytes.Length];
                EncryptAesGcm(dek.Bytes, nonce, plainBytes, ciphertext, tag, VaultFormatSpec.BuildSecretDekInfo(extensionId, key));

                var entry = new StoredSecretEntry(
                    metadata,
                    Convert.ToBase64String(nonce),
                    Convert.ToBase64String(tag),
                    Convert.ToBase64String(ciphertext));

                catalog.Entries[key.LocalName] = entry;
                await SaveCatalogLockedAsync(extensionId, catalog, rootKey.Bytes, ct).ConfigureAwait(false);
                return (entry, wasExisting);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool?> DeleteCoreAsync(ExtensionId extensionId, SecretKey key, CancellationToken cancellationToken)
    {
        return await RunIoAsync(async ct =>
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return (bool?)null;

            TouchActivity();
            var catalog = await LoadCatalogLockedAsync(extensionId, rootKey.Bytes, ct).ConfigureAwait(false);
            if (catalog is null || !catalog.Entries.Remove(key.LocalName))
                return false;

            await SaveCatalogLockedAsync(extensionId, catalog, rootKey.Bytes, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SecretCatalogFile?> LoadCatalogLockedAsync(ExtensionId extensionId, byte[] rootKey, CancellationToken ct)
    {
        var path = ComputeBlindCatalogPath(extensionId, rootKey);
        if (!await _home.Data.FileExistsAsync(path, ct).ConfigureAwait(false))
            return null;

        using var catalogKey = new SensitiveBuffer(DeriveCatalogKey(rootKey));
        return await LoadCatalogByPathLockedAsync(path, catalogKey.Bytes, ct).ConfigureAwait(false);
    }

    private async Task<SecretCatalogFile?> LoadCatalogByPathLockedAsync(UPath path, byte[] catalogKey, CancellationToken ct)
    {
        var blob = await AppHome.ReadBytesAsync(_home.Data, path, ct).ConfigureAwait(false);
        if (blob.Length < NonceBytes + TagBytes)
            throw new CryptographicException("Vault catalog file is truncated or corrupted.");

        var span = blob.AsSpan();
        using var plain = new SensitiveBuffer(DecryptAesGcm(
            catalogKey,
            span[..NonceBytes],
            span.Slice(NonceBytes, TagBytes),
            span[(NonceBytes + TagBytes)..],
            VaultFormatSpec.CatalogAad));
        return JsonSerializer.Deserialize<SecretCatalogFile>(plain.Bytes, JsonOptions);
    }

    private async Task SaveCatalogLockedAsync(ExtensionId extensionId, SecretCatalogFile catalog, byte[] rootKey, CancellationToken ct)
    {
        var path = ComputeBlindCatalogPath(extensionId, rootKey);
        if (catalog.Entries.Count == 0)
        {
            await AppHome.DeleteIfExistsAsync(_home.Data, path, recursive: false, ct).ConfigureAwait(false);
            return;
        }

        using var catalogKey = new SensitiveBuffer(DeriveCatalogKey(rootKey));
        using var plain = new SensitiveBuffer(JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions));
        var blob = EncryptBlob(catalogKey.Bytes, plain.Bytes, VaultFormatSpec.CatalogAad);
        await AppHome.WriteBytesAtomicallyAsync(_home.Data, path, blob, ct).ConfigureAwait(false);
    }

    private async Task<VaultHeaderRecord?> LoadHeaderLockedAsync(CancellationToken ct)
    {
        if (!await _home.Data.FileExistsAsync(VaultHeaderPath, ct).ConfigureAwait(false))
            return null;

        var bytes = await AppHome.ReadBytesAsync(_home.Data, VaultHeaderPath, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<VaultHeaderRecord>(bytes, JsonOptions);
    }

    private Task SaveHeaderLockedAsync(VaultHeaderRecord header, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(header, JsonOptions);
        return AppHome.WriteBytesAtomicallyAsync(_home.Data, VaultHeaderPath, bytes, ct);
    }

    private async Task<(PinEnvelopeRecord? Envelope, bool IsPersistent)> LoadPinEnvelopeLockedAsync(CancellationToken ct)
    {
        lock (_sessionLock)
        {
            if (_sessionPinEnvelope is not null)
                return (_sessionPinEnvelope, false);
        }

        return (await LoadDiskPinEnvelopeLockedAsync(ct).ConfigureAwait(false), true);
    }

    private async Task<PinEnvelopeRecord?> LoadDiskPinEnvelopeLockedAsync(CancellationToken ct)
    {
        if (!await _home.State.FileExistsAsync(PinEnvelopePath, ct).ConfigureAwait(false))
            return null;

        try
        {
            var bytes = await AppHome.ReadBytesAsync(_home.State, PinEnvelopePath, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<PinEnvelopeRecord>(bytes, JsonOptions);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task SavePinEnvelopeLockedAsync(PinEnvelopeRecord envelope, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        await AppHome.WriteBytesAtomicallyAsync(_home.State, PinEnvelopePath, bytes, ct).ConfigureAwait(false);
        _pinPersistent = true;
    }

    private async Task DeletePinEnvelopeAsync(CancellationToken ct)
    {
        await AppHome.DeleteIfExistsAsync(_home.State, PinEnvelopePath, recursive: false, ct).ConfigureAwait(false);
        _pinPersistent = false;
    }

    private void InstallUnlockedRootKey(ReadOnlySpan<byte> rootKey)
    {
        lock (_sessionLock)
        {
            ClearUnlockedRootKeyLocked();
            var mask = RandomNumberGenerator.GetBytes(KeyBytes);
            var masked = new byte[KeyBytes];
            for (var i = 0; i < KeyBytes; i++)
                masked[i] = (byte)(rootKey[i] ^ mask[i]);

            _sessionMask = mask;
            _maskedRootKey = masked;
            _state.Value = SecretVaultState.Unlocked;
            RescheduleIdleTimerLocked();
        }
    }

    private SensitiveBuffer? TryUnmaskRootKey()
    {
        lock (_sessionLock)
        {
            if (_maskedRootKey is null || _sessionMask is null)
                return null;

            var plain = new byte[KeyBytes];
            for (var i = 0; i < KeyBytes; i++)
                plain[i] = (byte)(_maskedRootKey[i] ^ _sessionMask[i]);

            return new SensitiveBuffer(plain);
        }
    }

    private void ClearUnlockedRootKeyLocked()
    {
        if (_maskedRootKey is not null)
        {
            CryptographicOperations.ZeroMemory(_maskedRootKey);
            _maskedRootKey = null;
        }

        if (_sessionMask is not null)
        {
            CryptographicOperations.ZeroMemory(_sessionMask);
            _sessionMask = null;
        }

        _idleTimer?.Dispose();
        _idleTimer = null;
    }

    private void TouchActivity()
    {
        lock (_sessionLock)
        {
            if (_maskedRootKey is not null)
                RescheduleIdleTimerLocked();
        }
    }

    private void RescheduleIdleTimerLocked()
    {
        _idleTimer?.Dispose();
        _idleTimer = null;

        if (_maskedRootKey is null || _autoLockTimeout == VaultAutoLockTimeout.OnExit || Volatile.Read(ref _disposed) != 0)
            return;

        _idleTimer = _time.CreateTimer(
            static state => ((EnvelopeSecretVault)state!).Lock(),
            this,
            TimeSpan.FromMinutes((int)_autoLockTimeout),
            Timeout.InfiniteTimeSpan);
    }

    private string ResolveExtensionDisplayName(ExtensionId extensionId) =>
        _resolveDisplayName?.Invoke(extensionId) ?? extensionId.Value;

    private void NotifySubscribers(ExtensionId extensionId, SecretChangedEvent evt)
    {
        Action<SecretChangedEvent>[] snapshot;
        lock (_subscribersLock)
        {
            if (!_subscribers.TryGetValue(extensionId, out var list) || list.Count == 0)
                return;

            snapshot = [.. list];
        }

        foreach (var callback in snapshot)
            callback(evt);
    }

    private async Task<T> RunIoAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await action(ct).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        lock (_sessionLock)
        {
            ClearUnlockedRootKeyLocked();
            _sessionPinEnvelope = null;
        }

        _timeoutSub?.Dispose();
        _state.Dispose();
        _vaultChanged.Dispose();
        _ioGate.Dispose();
        _unlockGate.Dispose();
    }

    private sealed class Subscription(EnvelopeSecretVault owner, ExtensionId extensionId, Action<SecretChangedEvent> callback) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            lock (owner._subscribersLock)
            {
                if (owner._subscribers.TryGetValue(extensionId, out var list))
                {
                    list.Remove(callback);
                    if (list.Count == 0)
                        owner._subscribers.Remove(extensionId);
                }
            }
        }
    }
}
