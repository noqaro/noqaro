using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Noqaro.Extensibility;
using R3;
using Zio;

namespace Noqaro.Kernel.Secrets;

public sealed class SecretVault : IDisposable
{
    private static readonly UPath VaultDataDirectory = VaultSpec.VaultDirectory;
    private static readonly UPath VaultHeaderPath = VaultSpec.VaultHeaderPath;
    private static readonly UPath PinEnvelopePath = VaultSpec.PinEnvelopePath;

    private readonly AppHome _home;
    private readonly ISecretPrompts _prompts;
    private readonly Func<ExtensionId, string>? _resolveDisplayName;
    private readonly TimeProvider _time;
    private readonly int _kdfIterations;

    private readonly AsyncLock _ioLock = new();
    private readonly AsyncLock _unlockLock = new();
    private readonly Lock _sessionLock = new();
    private readonly Lock _subscribersLock = new();
    private readonly Dictionary<ExtensionId, List<Action<SecretChangedEvent>>> _subscribers = [];

    private readonly SynchronizedReactiveProperty<SecretVaultState> _state;
    private readonly Subject<Unit> _vaultChanged = new();
    private readonly IDisposable? _timeoutSub;

    private byte[]? _maskedRootKey;
    private byte[]? _sessionMask;
    private VaultCrypto.PinEnvelopeRecord? _sessionPinEnvelope;
    private string _antiPhishingPhrase;
    private VaultAutoLockTimeout _autoLockTimeout;
    private ITimer? _idleTimer;
    private int _disposed;
    private volatile bool _pinPersistent;

    public SecretVault(
        AppHome home,
        ISecretPrompts? prompts = null,
        Func<ExtensionId, string>? resolveDisplayName = null,
        ISettings? settings = null,
        Setting<VaultAutoLockTimeout>? autoLockSetting = null,
        TimeProvider? timeProvider = null,
        int kdfIterations = VaultSpec.DefaultKdfIterations,
        VaultStartupState initialState = default)
    {
        _home = home;
        _prompts = prompts ?? NullSecretPrompts.Instance;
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

    public static async Task<SecretVault> CreateAsync(
        AppHome home,
        ISecretPrompts? prompts = null,
        Func<ExtensionId, string>? resolveDisplayName = null,
        ISettings? settings = null,
        Setting<VaultAutoLockTimeout>? autoLockSetting = null,
        TimeProvider? timeProvider = null,
        int kdfIterations = VaultSpec.DefaultKdfIterations,
        CancellationToken cancellationToken = default)
    {
        var initialState = await LoadStartupStateAsync(home, cancellationToken).ConfigureAwait(false);
        return new SecretVault(home, prompts, resolveDisplayName, settings, autoLockSetting, timeProvider, kdfIterations, initialState);
    }

    public static async Task<VaultStartupState> LoadStartupStateAsync(AppHome home, CancellationToken cancellationToken = default)
    {
        var pinPersistent = await home.State.FileExistsAsync(PinEnvelopePath, cancellationToken).ConfigureAwait(false);
        var hasHeader = await home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false);
        var antiPhishingPhrase = string.Empty;
        if (hasHeader)
        {
            try
            {
                var bytes = await AppHome.ReadBytesAsync(home.Data, VaultHeaderPath, cancellationToken).ConfigureAwait(false);
                var header = JsonSerializer.Deserialize<VaultCrypto.VaultHeaderRecord>(bytes, VaultCrypto.JsonOptions);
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

    public ISecrets CreateScoped(ExtensionId extensionId) => new ScopedSecrets(this, extensionId);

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
        using var dek = new VaultCrypto.SensitiveBuffer(VaultCrypto.DeriveEntryKey(rootKey.Bytes, extensionId, key));
        var plaintext = VaultCrypto.DecryptAesGcm(
            dek.Bytes,
            Convert.FromBase64String(entry.NonceBase64),
            Convert.FromBase64String(entry.TagBase64),
            Convert.FromBase64String(entry.CiphertextBase64),
            VaultSpec.BuildSecretDekInfo(extensionId, key));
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

        var value = await _prompts.PromptSecretAsync(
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

        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return SecretVaultLocked.Instance;

            TouchActivity();
            var catalog = await LoadCatalogLockedAsync(extensionId, rootKey.Bytes, cancellationToken).ConfigureAwait(false);
            if (catalog is null || catalog.Entries.Count == 0)
                return new SecretsListed([]);

            return new SecretsListed([.. catalog.Entries.Values.Select(static e => e.Metadata)]);
        }
    }

    public async Task<bool> InitializeWithMasterPasswordAsync(
        string masterPassword,
        string antiPhishingPhrase,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(masterPassword) || !VaultSpec.IsValidAntiPhishingPhrase(antiPhishingPhrase))
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        var normalizedPhrase = antiPhishingPhrase.Trim();

        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
                return false;

            using var rootKey = new VaultCrypto.SensitiveBuffer(RandomNumberGenerator.GetBytes(VaultCrypto.KeyBytes));
            var header = VaultCrypto.WrapRootKey(rootKey.Bytes, masterPassword, VaultSpec.VaultHeaderAad, _kdfIterations, normalizedPhrase);
            await SaveHeaderLockedAsync(header, cancellationToken).ConfigureAwait(false);

            lock (_sessionLock)
                _antiPhishingPhrase = normalizedPhrase;

            InstallUnlockedRootKey(rootKey.Bytes);
            _vaultChanged.OnNext(Unit.Default);
            return true;
        }
    }

    public async Task<bool> PromptAndInitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
            return _state.Value == SecretVaultState.Unlocked;

        var created = await _prompts.PromptCreateMasterPasswordAsync(cancellationToken).ConfigureAwait(false);
        return created is not null &&
               await InitializeWithMasterPasswordAsync(created.Value.MasterPassword, created.Value.AntiPhishingPhrase, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptUnlockAsync(string? requestingExtensionDisplayName = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
            return false;

        return _state.Value == SecretVaultState.Unlocked ||
               await EnsureUnlockedAsync(requestingExtensionDisplayName, SecretAccessMode.Interactive, createIfUninitialized: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptChangeMasterPasswordAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.Value != SecretVaultState.Unlocked)
            return false;

        var change = await _prompts.PromptChangeMasterPasswordAsync(AntiPhishingPhrase, VerifyMasterPasswordAsync, cancellationToken).ConfigureAwait(false);
        return change is not null &&
               await ChangeMasterPasswordAsync(change.Value.CurrentPassword, change.Value.NewPassword, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptSetPinAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.Value != SecretVaultState.Unlocked)
            return false;

        var pinResult = await _prompts.PromptSetPinAsync(AntiPhishingPhrase, IsPinPersistent, cancellationToken).ConfigureAwait(false);
        return pinResult is not null &&
               await SetPinAsync(pinResult.Value.Pin, pinResult.Value.PersistAcrossRestarts, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PromptEditAntiPhishingPhraseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.Value != SecretVaultState.Unlocked)
            return false;

        var updated = await _prompts.PromptEditAntiPhishingPhraseAsync(AntiPhishingPhrase, cancellationToken).ConfigureAwait(false);
        return updated is not null &&
               await UpdateAntiPhishingPhraseAsync(updated, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VaultUnlockAttemptResult> TryUnlockAsync(VaultUnlockAttempt attempt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrEmpty(attempt.Value))
        {
            return attempt.UsedPin
                ? new VaultWrongPin(await GetRemainingPinAttemptsAsync(cancellationToken).ConfigureAwait(false))
                : VaultWrongMasterPassword.Instance;
        }

        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await _home.Data.FileExistsAsync(VaultHeaderPath, cancellationToken).ConfigureAwait(false))
                return VaultWrongMasterPassword.Instance;

            if (attempt.UsedPin)
                return await TryUnlockWithPinLockedAsync(attempt.Value, cancellationToken).ConfigureAwait(false);

            var header = await LoadHeaderLockedAsync(cancellationToken).ConfigureAwait(false);
            if (header is null || !VaultCrypto.TryUnwrapRootKey(header, attempt.Value, VaultSpec.VaultHeaderAad, out var rootKeyBytes))
                return VaultWrongMasterPassword.Instance;

            using var rootKey = new VaultCrypto.SensitiveBuffer(rootKeyBytes);
            lock (_sessionLock)
                _antiPhishingPhrase = header.AntiPhishingPhrase;

            InstallUnlockedRootKey(rootKey.Bytes);
            await ResetPinFailedAttemptsLockedAsync(cancellationToken).ConfigureAwait(false);
            _vaultChanged.OnNext(Unit.Default);
            return VaultUnlocked.Instance;
        }
    }

    public async Task<bool> VerifyMasterPasswordAsync(string masterPassword, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(masterPassword))
            return false;

        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var header = await LoadHeaderLockedAsync(cancellationToken).ConfigureAwait(false);
            if (header is null || !VaultCrypto.TryUnwrapRootKey(header, masterPassword, VaultSpec.VaultHeaderAad, out var rootKeyBytes))
                return false;

            CryptographicOperations.ZeroMemory(rootKeyBytes);
            return true;
        }
    }

    public async Task<bool> ChangeMasterPasswordAsync(string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(currentPassword) || string.IsNullOrEmpty(newPassword))
            return false;

        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var header = await LoadHeaderLockedAsync(cancellationToken).ConfigureAwait(false);
            if (header is null || !VaultCrypto.TryUnwrapRootKey(header, currentPassword, VaultSpec.VaultHeaderAad, out var rootKeyBytes))
                return false;

            using var rootKey = new VaultCrypto.SensitiveBuffer(rootKeyBytes);
            var updatedHeader = VaultCrypto.WrapRootKey(rootKey.Bytes, newPassword, VaultSpec.VaultHeaderAad, _kdfIterations, header.AntiPhishingPhrase);
            await SaveHeaderLockedAsync(updatedHeader, cancellationToken).ConfigureAwait(false);

            InstallUnlockedRootKey(rootKey.Bytes);
            _vaultChanged.OnNext(Unit.Default);
            return true;
        }
    }

    public async Task<bool> UpdateAntiPhishingPhraseAsync(string newPhrase, CancellationToken cancellationToken = default)
    {
        if (!VaultSpec.IsValidAntiPhishingPhrase(newPhrase))
            return false;

        var normalized = newPhrase.Trim();
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return false;

            var header = await LoadHeaderLockedAsync(cancellationToken).ConfigureAwait(false);
            if (header is null)
                return false;

            await SaveHeaderLockedAsync(header with { AntiPhishingPhrase = normalized }, cancellationToken).ConfigureAwait(false);

            lock (_sessionLock)
                _antiPhishingPhrase = normalized;

            TouchActivity();
            _vaultChanged.OnNext(Unit.Default);
            return true;
        }
    }

    public async Task<bool> SetPinAsync(string pin, bool persistAcrossRestarts, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(pin) || pin.Length < VaultSpec.MinPinLength || pin.Length > VaultSpec.MaxPinLength)
            return false;

        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return false;

            TouchActivity();
            var envelope = VaultCrypto.WrapPinRootKey(rootKey.Bytes, pin, _kdfIterations);
            if (persistAcrossRestarts)
            {
                await SavePinEnvelopeLockedAsync(envelope, cancellationToken).ConfigureAwait(false);
                lock (_sessionLock)
                    _sessionPinEnvelope = null;
            }
            else
            {
                await DeletePinEnvelopeAsync(cancellationToken).ConfigureAwait(false);
                lock (_sessionLock)
                    _sessionPinEnvelope = envelope;
            }

            _vaultChanged.OnNext(Unit.Default);
            return true;
        }
    }

    public async Task<bool> SetPinPersistenceAsync(bool persistAcrossRestarts, CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var (envelope, currentlyPersistent) = await LoadPinEnvelopeLockedAsync(cancellationToken).ConfigureAwait(false);
            if (envelope is null)
                return false;

            if (currentlyPersistent == persistAcrossRestarts)
                return true;

            if (persistAcrossRestarts)
            {
                await SavePinEnvelopeLockedAsync(envelope, cancellationToken).ConfigureAwait(false);
                lock (_sessionLock)
                    _sessionPinEnvelope = null;
            }
            else
            {
                lock (_sessionLock)
                    _sessionPinEnvelope = envelope;
                await DeletePinEnvelopeAsync(cancellationToken).ConfigureAwait(false);
            }

            _vaultChanged.OnNext(Unit.Default);
            return true;
        }
    }

    public async Task RemovePinAsync(CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            lock (_sessionLock)
                _sessionPinEnvelope = null;

            await DeletePinEnvelopeAsync(cancellationToken).ConfigureAwait(false);
            _vaultChanged.OnNext(Unit.Default);
        }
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
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            lock (_sessionLock)
            {
                ClearUnlockedRootKeyLocked();
                _sessionPinEnvelope = null;
                _antiPhishingPhrase = string.Empty;
            }

            await AppHome.DeleteIfExistsAsync(_home.Data, VaultDataDirectory, recursive: true, cancellationToken).ConfigureAwait(false);
            await DeletePinEnvelopeAsync(cancellationToken).ConfigureAwait(false);

            _state.Value = SecretVaultState.Uninitialized;
            _vaultChanged.OnNext(Unit.Default);
        }
    }

    public async Task<ImmutableArray<StoredSecretAuditItem>> ListAllForAuditAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.Value != SecretVaultState.Unlocked || !await _home.Data.DirectoryExistsAsync(VaultDataDirectory, cancellationToken).ConfigureAwait(false))
            return [];

        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return [];

            TouchActivity();
            using var catalogKey = new VaultCrypto.SensitiveBuffer(VaultCrypto.DeriveCatalogKey(rootKey.Bytes));
            var builder = ImmutableArray.CreateBuilder<StoredSecretAuditItem>();

            await foreach (var file in _home.Data.EnumerateFilesAsync(VaultDataDirectory, $"{VaultSpec.CatalogFilePrefix}*{VaultSpec.CatalogFileExtension}", cancellationToken).ConfigureAwait(false))
            {
                VaultCrypto.SecretCatalogFile? catalog;
                try
                {
                    catalog = await LoadCatalogByPathLockedAsync(file, catalogKey.Bytes, cancellationToken).ConfigureAwait(false);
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
        }
    }

    public async Task<bool> DeleteForAuditAsync(ExtensionId extensionId, SecretKey key, CancellationToken cancellationToken = default)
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
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return;

            var path = VaultCrypto.ComputeBlindCatalogPath(extensionId, rootKey.Bytes);
            if (await _home.Data.FileExistsAsync(path, cancellationToken).ConfigureAwait(false))
            {
                await _home.Data.DeleteFileAsync(path, cancellationToken).ConfigureAwait(false);
                _vaultChanged.OnNext(Unit.Default);
            }
        }
    }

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

        using (await _unlockLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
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

            return await _prompts.PromptUnlockVaultAsync(
                context,
                TryUnlockAsync,
                async ct =>
                {
                    await ResetVaultAsync(ct).ConfigureAwait(false);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<VaultUnlockAttemptResult> TryUnlockWithPinLockedAsync(string pin, CancellationToken ct)
    {
        var (envelope, isPersistent) = await LoadPinEnvelopeLockedAsync(ct).ConfigureAwait(false);
        if (envelope is null)
            return VaultPinRevoked.Instance;

        if (VaultCrypto.TryUnwrapPinRootKey(envelope, pin, out var rootKeyBytes))
        {
            using var rootKey = new VaultCrypto.SensitiveBuffer(rootKeyBytes);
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
        if (nextFailures >= VaultSpec.MaxPinFailedAttempts)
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

        return new VaultWrongPin(VaultSpec.MaxPinFailedAttempts - nextFailures);
    }

    private async Task ResetPinFailedAttemptsLockedAsync(CancellationToken ct)
    {
        VaultCrypto.PinEnvelopeRecord? mem;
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
        VaultCrypto.PinEnvelopeRecord? envelope;
        lock (_sessionLock)
            envelope = _sessionPinEnvelope;

        if (envelope is null && await _home.State.FileExistsAsync(PinEnvelopePath, ct).ConfigureAwait(false))
        {
            try
            {
                var bytes = await AppHome.ReadBytesAsync(_home.State, PinEnvelopePath, ct).ConfigureAwait(false);
                envelope = JsonSerializer.Deserialize<VaultCrypto.PinEnvelopeRecord>(bytes, VaultCrypto.JsonOptions);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                envelope = null;
            }
        }

        return envelope is null
            ? 0
            : Math.Max(0, VaultSpec.MaxPinFailedAttempts - envelope.FailedAttempts);
    }

    private async Task<VaultCrypto.StoredSecretEntry?> TryReadEntryAsync(ExtensionId extensionId, SecretKey key, CancellationToken cancellationToken)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return null;

            TouchActivity();
            var catalog = await LoadCatalogLockedAsync(extensionId, rootKey.Bytes, cancellationToken).ConfigureAwait(false);
            return catalog is not null && catalog.Entries.TryGetValue(key.LocalName, out var entry) ? entry : null;
        }
    }

    private async Task<(VaultCrypto.StoredSecretEntry Entry, bool WasExisting)?> WriteEntryCoreAsync(
        ExtensionId extensionId,
        SecretKey key,
        string plaintext,
        SecretOptions? options,
        CancellationToken cancellationToken)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return null;

            TouchActivity();
            var catalog = await LoadCatalogLockedAsync(extensionId, rootKey.Bytes, cancellationToken).ConfigureAwait(false)
                          ?? new VaultCrypto.SecretCatalogFile { ExtensionId = extensionId.Value };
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
                using var dek = new VaultCrypto.SensitiveBuffer(VaultCrypto.DeriveEntryKey(rootKey.Bytes, extensionId, key));
                var nonce = RandomNumberGenerator.GetBytes(VaultCrypto.NonceBytes);
                var tag = new byte[VaultCrypto.TagBytes];
                var ciphertext = new byte[plainBytes.Length];
                VaultCrypto.EncryptAesGcm(dek.Bytes, nonce, plainBytes, ciphertext, tag, VaultSpec.BuildSecretDekInfo(extensionId, key));

                var entry = new VaultCrypto.StoredSecretEntry(
                    metadata,
                    Convert.ToBase64String(nonce),
                    Convert.ToBase64String(tag),
                    Convert.ToBase64String(ciphertext));

                catalog.Entries[key.LocalName] = entry;
                await SaveCatalogLockedAsync(extensionId, catalog, rootKey.Bytes, cancellationToken).ConfigureAwait(false);
                return (entry, wasExisting);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
    }

    private async Task<bool?> DeleteCoreAsync(ExtensionId extensionId, SecretKey key, CancellationToken cancellationToken)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            using var rootKey = TryUnmaskRootKey();
            if (rootKey is null)
                return null;

            TouchActivity();
            var catalog = await LoadCatalogLockedAsync(extensionId, rootKey.Bytes, cancellationToken).ConfigureAwait(false);
            if (catalog is null || !catalog.Entries.Remove(key.LocalName))
                return false;

            await SaveCatalogLockedAsync(extensionId, catalog, rootKey.Bytes, cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private async Task<VaultCrypto.SecretCatalogFile?> LoadCatalogLockedAsync(ExtensionId extensionId, byte[] rootKey, CancellationToken ct)
    {
        var path = VaultCrypto.ComputeBlindCatalogPath(extensionId, rootKey);
        if (!await _home.Data.FileExistsAsync(path, ct).ConfigureAwait(false))
            return null;

        using var catalogKey = new VaultCrypto.SensitiveBuffer(VaultCrypto.DeriveCatalogKey(rootKey));
        return await LoadCatalogByPathLockedAsync(path, catalogKey.Bytes, ct).ConfigureAwait(false);
    }

    private async Task<VaultCrypto.SecretCatalogFile?> LoadCatalogByPathLockedAsync(UPath path, byte[] catalogKey, CancellationToken ct)
    {
        var blob = await AppHome.ReadBytesAsync(_home.Data, path, ct).ConfigureAwait(false);
        if (blob.Length < VaultCrypto.NonceBytes + VaultCrypto.TagBytes)
            throw new CryptographicException("Vault catalog file is truncated or corrupted.");

        var span = blob.AsSpan();
        using var plain = new VaultCrypto.SensitiveBuffer(VaultCrypto.DecryptAesGcm(
            catalogKey,
            span[..VaultCrypto.NonceBytes],
            span.Slice(VaultCrypto.NonceBytes, VaultCrypto.TagBytes),
            span[(VaultCrypto.NonceBytes + VaultCrypto.TagBytes)..],
            VaultSpec.CatalogAad));
        return JsonSerializer.Deserialize<VaultCrypto.SecretCatalogFile>(plain.Bytes, VaultCrypto.JsonOptions);
    }

    private async Task SaveCatalogLockedAsync(ExtensionId extensionId, VaultCrypto.SecretCatalogFile catalog, byte[] rootKey, CancellationToken ct)
    {
        var path = VaultCrypto.ComputeBlindCatalogPath(extensionId, rootKey);
        if (catalog.Entries.Count == 0)
        {
            await AppHome.DeleteIfExistsAsync(_home.Data, path, recursive: false, ct).ConfigureAwait(false);
            return;
        }

        using var catalogKey = new VaultCrypto.SensitiveBuffer(VaultCrypto.DeriveCatalogKey(rootKey));
        using var plain = new VaultCrypto.SensitiveBuffer(JsonSerializer.SerializeToUtf8Bytes(catalog, VaultCrypto.JsonOptions));
        var blob = VaultCrypto.EncryptBlob(catalogKey.Bytes, plain.Bytes, VaultSpec.CatalogAad);
        await AppHome.WriteBytesAtomicallyAsync(_home.Data, path, blob, ct).ConfigureAwait(false);
    }

    private async Task<VaultCrypto.VaultHeaderRecord?> LoadHeaderLockedAsync(CancellationToken ct)
    {
        if (!await _home.Data.FileExistsAsync(VaultHeaderPath, ct).ConfigureAwait(false))
            return null;

        var bytes = await AppHome.ReadBytesAsync(_home.Data, VaultHeaderPath, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<VaultCrypto.VaultHeaderRecord>(bytes, VaultCrypto.JsonOptions);
    }

    private Task SaveHeaderLockedAsync(VaultCrypto.VaultHeaderRecord header, CancellationToken ct) =>
        AppHome.WriteBytesAtomicallyAsync(_home.Data, VaultHeaderPath, JsonSerializer.SerializeToUtf8Bytes(header, VaultCrypto.JsonOptions), ct);

    private async Task<(VaultCrypto.PinEnvelopeRecord? Envelope, bool IsPersistent)> LoadPinEnvelopeLockedAsync(CancellationToken ct)
    {
        lock (_sessionLock)
        {
            if (_sessionPinEnvelope is not null)
                return (_sessionPinEnvelope, false);
        }

        return (await LoadDiskPinEnvelopeLockedAsync(ct).ConfigureAwait(false), true);
    }

    private async Task<VaultCrypto.PinEnvelopeRecord?> LoadDiskPinEnvelopeLockedAsync(CancellationToken ct)
    {
        if (!await _home.State.FileExistsAsync(PinEnvelopePath, ct).ConfigureAwait(false))
            return null;

        try
        {
            var bytes = await AppHome.ReadBytesAsync(_home.State, PinEnvelopePath, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<VaultCrypto.PinEnvelopeRecord>(bytes, VaultCrypto.JsonOptions);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task SavePinEnvelopeLockedAsync(VaultCrypto.PinEnvelopeRecord envelope, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, VaultCrypto.JsonOptions);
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
            var mask = RandomNumberGenerator.GetBytes(VaultCrypto.KeyBytes);
            var masked = new byte[VaultCrypto.KeyBytes];
            for (var i = 0; i < VaultCrypto.KeyBytes; i++)
                masked[i] = (byte)(rootKey[i] ^ mask[i]);

            _sessionMask = mask;
            _maskedRootKey = masked;
            _state.Value = SecretVaultState.Unlocked;
            RescheduleIdleTimerLocked();
        }
    }

    private VaultCrypto.SensitiveBuffer? TryUnmaskRootKey()
    {
        lock (_sessionLock)
        {
            if (_maskedRootKey is null || _sessionMask is null)
                return null;

            var plain = new byte[VaultCrypto.KeyBytes];
            for (var i = 0; i < VaultCrypto.KeyBytes; i++)
                plain[i] = (byte)(_maskedRootKey[i] ^ _sessionMask[i]);

            return new VaultCrypto.SensitiveBuffer(plain);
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
            static state => ((SecretVault)state!).Lock(),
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
        _ioLock.Dispose();
        _unlockLock.Dispose();
    }

    private sealed class Subscription(SecretVault owner, ExtensionId extensionId, Action<SecretChangedEvent> callback) : IDisposable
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

    private sealed class ScopedSecrets(SecretVault vault, ExtensionId extensionId) : ISecrets
    {
        public ReadOnlyReactiveProperty<SecretVaultState> State => vault.State;

        public Task<SecretReadResult> GetAsync(
            SecretKey key,
            SecretAccessMode mode = SecretAccessMode.Interactive,
            CancellationToken ct = default) =>
            vault.GetForExtensionAsync(extensionId, key, mode, ct);

        public Task<SecretMetadataResult> GetMetadataAsync(
            SecretKey key,
            SecretAccessMode mode = SecretAccessMode.Silent,
            CancellationToken ct = default) =>
            vault.GetMetadataAsync(extensionId, key, mode, ct);

        public Task<SecretWriteResult> SetAsync(
            SecretKey key,
            string value,
            SecretOptions? options = null,
            CancellationToken ct = default) =>
            vault.SetForExtensionAsync(extensionId, key, value, options, ct);

        public Task<SecretPromptResult> PromptAndStoreAsync(
            SecretKey key,
            SecretPromptRequest prompt,
            SecretOptions? options = null,
            CancellationToken ct = default) =>
            vault.PromptAndStoreForExtensionAsync(extensionId, key, prompt, options, ct);

        public Task<SecretDeleteResult> DeleteAsync(SecretKey key, CancellationToken ct = default) =>
            vault.DeleteAsync(extensionId, key, ct);

        public Task<SecretListResult> ListAsync(
            SecretAccessMode mode = SecretAccessMode.Silent,
            CancellationToken ct = default) =>
            vault.ListAsync(extensionId, mode, ct);

        public Observable<SecretChangedEvent> Changes =>
            Observable.Create<SecretChangedEvent>(observer => vault.Subscribe(extensionId, observer.OnNext));
    }
}
