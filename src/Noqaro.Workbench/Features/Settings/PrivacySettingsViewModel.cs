using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Privacy;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.Settings;

internal sealed partial class PrivacySettingsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private readonly DeviceIdentityService _deviceIdentity;
    private readonly IDialogs _dialogs;
    private readonly IClipboard _clipboard;
    private readonly ILocalization _localization;
    private readonly CompositeDisposable _subscriptions = [];

    [ObservableProperty]
    public partial string HostDeviceId { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool GlobalPrivacyControl { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string? StatusMessage { get; set; }

    public PrivacySettingsViewModel(
        DeviceIdentityService deviceIdentity,
        IDialogs dialogs,
        IClipboard clipboard,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _deviceIdentity = deviceIdentity;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _localization = localization;

        HostDeviceId = _deviceIdentity.HostDeviceId.CurrentValue;
        GlobalPrivacyControl = _deviceIdentity.GlobalPrivacyControl.CurrentValue;

        _subscriptions.Add(_deviceIdentity.HostDeviceId.Skip(1).Subscribe(id => ui.Post(() => HostDeviceId = id)));
        _subscriptions.Add(_deviceIdentity.GlobalPrivacyControl.Skip(1).Subscribe(v => ui.Post(() => GlobalPrivacyControl = v)));
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    [RelayCommand]
    private async Task CopyDeviceIdAsync()
    {
        await _clipboard.WriteTextAsync(HostDeviceId);
        StatusMessage = _localization[L10n.SettingsPrivacyDeviceIdCopied];
    }

    [RelayCommand]
    private async Task ResetDeviceIdAsync()
    {
        var confirmed = await _dialogs.ConfirmAsync(
            _localization[L10n.SettingsPrivacyDeviceIdResetMessage],
            _localization[L10n.SettingsPrivacyDeviceIdResetTitle],
            confirmText: _localization[L10n.SettingsPrivacyDeviceIdResetButton],
            cancelText: _localization[L10n.CommonCancel]);

        if (!confirmed)
            return;

        await _deviceIdentity.ResetAsync();
        StatusMessage = _localization[L10n.SettingsPrivacyDeviceIdResetDone];
    }

    [RelayCommand]
    private Task ToggleGlobalPrivacyControlAsync() =>
        _deviceIdentity.SetGlobalPrivacyControlAsync(!GlobalPrivacyControl);

    public void Dispose() => _subscriptions.Dispose();
}
