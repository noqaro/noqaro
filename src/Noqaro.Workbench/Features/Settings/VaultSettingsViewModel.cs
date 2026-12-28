using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Secrets;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.Settings;

internal sealed record VaultAutoLockOption(VaultAutoLockTimeout Timeout, string Label);

internal sealed partial class StoredSecretAuditRowViewModel(
    StoredSecretAuditItem item,
    ILocalization localization,
    Func<StoredSecretAuditItem, Task> deleteAsync) : ObservableObject
{
    public string DisplayName => item.Metadata.DisplayName ?? item.Metadata.Key.LocalName;
    public string ExtensionDisplayName => item.ExtensionDisplayName;
    public string KeyName => item.Metadata.Key.LocalName;
    public string UpdatedText => localization.Format(
        L10n.SecurityVaultSecretUpdated,
        ("timestamp", item.Metadata.UpdatedAt));

    [RelayCommand]
    private Task DeleteAsync() => deleteAsync(item);
}

internal sealed partial class VaultSettingsViewModel : ViewModelBase, ISettingsPage, IInitialize, IDisposable
{
    private readonly SettingsService _settings;
    private readonly EnvelopeSecretVault _vault;
    private readonly IDialogs _dialogs;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly IDisposable _settingsSub;
    private readonly IDisposable _vaultSub;
    private bool _syncing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUninitialized))]
    [NotifyPropertyChangedFor(nameof(IsLocked))]
    [NotifyPropertyChangedFor(nameof(IsUnlocked))]
    public partial SecretVaultState VaultState { get; private set; }

    [ObservableProperty]
    public partial string AntiPhishingPhrase { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinModeBadgeText))]
    public partial bool IsPinConfigured { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinModeBadgeText))]
    public partial bool IsPinPersistent { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<VaultAutoLockOption> AutoLockOptions { get; private set; }

    [ObservableProperty]
    public partial VaultAutoLockOption SelectedAutoLock { get; set; }

    [ObservableProperty]
    public partial bool HasStoredSecrets { get; private set; }

    public ObservableCollection<StoredSecretAuditRowViewModel> StoredSecrets { get; } = [];

    public VaultSettingsViewModel(
        SettingsService settings,
        EnvelopeSecretVault vault,
        IDialogs dialogs,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _settings = settings;
        _vault = vault;
        _dialogs = dialogs;
        _localization = localization;
        _ui = ui;

        AutoLockOptions = BuildAutoLockOptions();
        SelectedAutoLock = AutoLockOptions[0];

        RefreshStateSync();

        _settingsSub = _settings.SubscribeDocument(_ => _ui.Post(RefreshStateSync));
        _vaultSub = _vault.VaultChanged.Subscribe(_ => _ui.Post(HandleVaultChanged));
    }

    public Task InitializeAsync(CancellationToken cancellationToken) => RefreshSecretsAsync(cancellationToken);

    private void HandleVaultChanged()
    {
        RefreshStateSync();
        RefreshSecretsAsync().ObserveBackground();
    }

    public bool IsUninitialized => VaultState == SecretVaultState.Uninitialized;
    public bool IsLocked => VaultState == SecretVaultState.Locked;
    public bool IsUnlocked => VaultState == SecretVaultState.Unlocked;

    public string PinModeBadgeText => _localization[IsPinPersistent
        ? L10n.SecurityVaultPinModePersistent
        : L10n.SecurityVaultPinModeSession];

    protected override void OnLocaleChanged()
    {
        _syncing = true;
        var currentTimeout = SelectedAutoLock.Timeout;
        AutoLockOptions = BuildAutoLockOptions();
        SelectedAutoLock = AutoLockOptions.FirstOrDefault(o => o.Timeout == currentTimeout) ?? AutoLockOptions[0];
        _syncing = false;
        OnPropertyChanged(nameof(PinModeBadgeText));
        RefreshSecretsAsync().ObserveBackground();
    }

    partial void OnSelectedAutoLockChanged(VaultAutoLockOption value)
    {
        if (_syncing || value is null)
            return;

        if (_settings.Get(WorkbenchSettings.VaultAutoLockTimeout) != value.Timeout)
            _settings.SetAsync(WorkbenchSettings.VaultAutoLockTimeout, value.Timeout).ObserveBackground();
    }

    partial void OnIsPinPersistentChanged(bool value)
    {
        if (_syncing || !IsPinConfigured)
            return;

        _vault.SetPinPersistenceAsync(value).ObserveBackground();
    }

    [RelayCommand]
    private async Task CreateMasterPasswordAsync()
    {
        await _vault.PromptAndInitializeAsync();
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        await _vault.PromptUnlockAsync();
    }

    [RelayCommand]
    private void Lock() => _vault.Lock();

    [RelayCommand]
    private Task ChangeMasterPasswordAsync() => _vault.PromptChangeMasterPasswordAsync();

    [RelayCommand]
    private Task EditAntiPhishingPhraseAsync() => _vault.PromptEditAntiPhishingPhraseAsync();

    [RelayCommand]
    private Task SetOrChangePinAsync() => _vault.PromptSetPinAsync();

    [RelayCommand]
    private Task RemovePinAsync() => _vault.RemovePinAsync();

    [RelayCommand]
    private async Task ResetVaultAsync()
    {
        var confirmed = await _dialogs.ConfirmAsync(
            _localization[L10n.VaultResetConfirmMessage],
            _localization[L10n.VaultResetConfirmTitle],
            confirmText: _localization[L10n.VaultResetConfirmButton],
            cancelText: _localization[L10n.CommonCancel]);

        if (!confirmed)
            return;

        await _vault.ResetVaultAsync();
    }

    private async Task DeleteSecretAsync(StoredSecretAuditItem item)
    {
        var displayName = item.Metadata.DisplayName ?? item.Metadata.Key.LocalName;
        var confirmed = await _dialogs.ConfirmAsync(
            _localization.Format(
                L10n.SecurityVaultSecretDeleteMessage,
                ("name", displayName),
                ("extension", item.ExtensionDisplayName)),
            _localization[L10n.SecurityVaultSecretDeleteTooltip],
            confirmText: _localization[L10n.CommonDelete],
            cancelText: _localization[L10n.CommonCancel]);

        if (!confirmed)
            return;

        await _vault.DeleteForAuditAsync(item.ExtensionId, item.Metadata.Key);
    }

    private void RefreshStateSync()
    {
        _syncing = true;
        VaultState = _vault.State.CurrentValue;
        AntiPhishingPhrase = _vault.AntiPhishingPhrase;
        IsPinConfigured = _vault.IsPinConfigured;
        IsPinPersistent = _vault.IsPinPersistent;

        var timeout = _settings.Get(WorkbenchSettings.VaultAutoLockTimeout);
        SelectedAutoLock = AutoLockOptions.FirstOrDefault(o => o.Timeout == timeout) ?? AutoLockOptions[0];
        _syncing = false;
    }

    private async Task RefreshSecretsAsync(CancellationToken cancellationToken = default)
    {
        if (_vault.State.CurrentValue != SecretVaultState.Unlocked)
        {
            StoredSecrets.Clear();
            HasStoredSecrets = false;
            return;
        }

        var items = await _vault.ListAllForAuditAsync(cancellationToken);
        StoredSecrets.Clear();
        foreach (var item in items)
            StoredSecrets.Add(new StoredSecretAuditRowViewModel(item, _localization, DeleteSecretAsync));

        HasStoredSecrets = StoredSecrets.Count > 0;
    }

    private IReadOnlyList<VaultAutoLockOption> BuildAutoLockOptions() =>
    [
        new(VaultAutoLockTimeout.OnExit, _localization[L10n.SecurityVaultAutoLockOnExit]),
        new(VaultAutoLockTimeout.Minutes5, _localization[L10n.SecurityVaultAutoLock5m]),
        new(VaultAutoLockTimeout.Minutes15, _localization[L10n.SecurityVaultAutoLock15m]),
        new(VaultAutoLockTimeout.Minutes60, _localization[L10n.SecurityVaultAutoLock60m]),
    ];

    public void Dispose()
    {
        _settingsSub.Dispose();
        _vaultSub.Dispose();
    }
}
