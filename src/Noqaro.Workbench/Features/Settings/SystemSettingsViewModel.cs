using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Features.Settings;

internal sealed partial class SystemSettingsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private readonly SettingsService _settings;
    private readonly IUriProtocolRegistrar _protocolRegistrar;
    private readonly IShellContextMenuRegistrar _contextMenuRegistrar;
    private readonly ILocalization _localization;
    private readonly IDisposable _subscription;

    [ObservableProperty]
    public partial bool IsProtocolSupported { get; private set; }

    [ObservableProperty]
    public partial bool IsProtocolRegistered { get; private set; }

    [ObservableProperty]
    public partial bool IsContextMenuSupported { get; private set; }

    [ObservableProperty]
    public partial bool IsFileContextMenuRegistered { get; private set; }

    [ObservableProperty]
    public partial bool HasOutdatedRegistration { get; private set; }

    [ObservableProperty]
    public partial bool IsDeveloperMode { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    public partial string? ActionError { get; private set; }

    public SystemSettingsViewModel(
        SettingsService settings,
        IUriProtocolRegistrar protocolRegistrar,
        IShellContextMenuRegistrar contextMenuRegistrar,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _settings = settings;
        _protocolRegistrar = protocolRegistrar;
        _contextMenuRegistrar = contextMenuRegistrar;
        _localization = localization;
        RefreshSettings();
        RefreshIntegrationStatus();
        _subscription = _settings.SubscribeDocument(_ => ui.Post(RefreshSettings));
    }

    protected override void OnLocaleChanged() => RefreshIntegrationStatus();

    public bool HasActionError => !string.IsNullOrWhiteSpace(ActionError);

    [RelayCommand]
    private Task ToggleDeveloperModeAsync() =>
        _settings.SetAsync(WorkbenchSettings.DeveloperMode, !IsDeveloperMode);

    [RelayCommand]
    private void ToggleProtocol()
    {
        ActionError = null;
        var result = IsProtocolRegistered
            ? _protocolRegistrar.Unregister()
            : _protocolRegistrar.Register();

        ActionError = result switch
        {
            ProtocolRegistered or ProtocolUnregistered => null,
            ProtocolRegistrationUnsupported unsupported => unsupported.Reason,
            ProtocolRegistrationFailed failed => IsProtocolRegistered
                ? _localization.Format(L10n.DeveloperProtocolRemoveFailed, ("reason", failed.Reason))
                : _localization.Format(L10n.DeveloperProtocolRegisterFailed, ("reason", failed.Reason))
        };
        RefreshIntegrationStatus();
    }

    [RelayCommand]
    private void ToggleFileContextMenu()
    {
        ActionError = null;
        var result = _contextMenuRegistrar.SetFileMenu(
            !IsFileContextMenuRegistered,
            _localization[L10n.SystemIntegrationContextMenuLabel]);

        ApplyContextMenuResult(result);
        RefreshIntegrationStatus();
    }

    [RelayCommand]
    private void UpdateRegistrationPaths()
    {
        ActionError = null;
        var label = _localization[L10n.SystemIntegrationContextMenuLabel];

        var protocolStatus = _protocolRegistrar.GetStatus();
        if (protocolStatus.IsSupported && protocolStatus.RegisteredCommand is not null && !protocolStatus.IsRegistered)
        {
            if (_protocolRegistrar.Register() is ProtocolRegistrationFailed failed)
                ActionError = _localization.Format(L10n.DeveloperProtocolRegisterFailed, ("reason", failed.Reason));
        }

        var menuStatus = _contextMenuRegistrar.GetStatus();
        if (menuStatus.IsSupported && menuStatus.IsFileRegistered)
            ApplyContextMenuResult(_contextMenuRegistrar.SetFileMenu(true, label));

        RefreshIntegrationStatus();
    }

    private void ApplyContextMenuResult(ShellContextMenuResult result)
    {
        switch (result)
        {
            case ShellContextMenuUpdated:
                break;
            case ShellContextMenuUnsupported unsupported:
                ActionError = unsupported.Reason;
                break;
            case ShellContextMenuFailed failed:
                ActionError = _localization.Format(L10n.SystemIntegrationContextMenuFailed, ("reason", failed.Reason));
                break;
        }
    }

    private void RefreshSettings()
    {
        IsDeveloperMode = _settings.Get(WorkbenchSettings.DeveloperMode);
    }

    private void RefreshIntegrationStatus()
    {
        var protocol = _protocolRegistrar.GetStatus();
        IsProtocolSupported = protocol.IsSupported;
        IsProtocolRegistered = protocol.IsRegistered;
        var protocolOutdated = protocol.IsSupported && protocol.RegisteredCommand is not null && !protocol.IsRegistered;

        var menu = _contextMenuRegistrar.GetStatus();
        IsContextMenuSupported = menu.IsSupported;
        IsFileContextMenuRegistered = menu.IsFileRegistered;

        HasOutdatedRegistration = protocolOutdated || menu.HasOutdatedPath;
    }

    public void Dispose() => _subscription.Dispose();
}
