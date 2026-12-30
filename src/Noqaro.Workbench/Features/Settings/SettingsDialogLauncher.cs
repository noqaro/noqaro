using Avalonia;
using Avalonia.Controls;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Settings;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.Settings;

internal sealed class SettingsDialogLauncher(
    IDialogHost dialogs,
    SettingsCatalog catalog,
    ExtensionStateStore manifests,
    ContributionRegistry contributions,
    ILocalization localization,
    IUiDispatcher ui,
    ProductIdentity product) : IDisposable
{
    private const string SingleInstanceKey = "noqaro.workbench.settings";
    private StandardDialogWindow? _openWindow;
    private SettingsView? _openView;

    internal StandardDialogWindow? OpenWindow => _openWindow;

    public async Task ShowOrActivateAsync(string? targetKey = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await ui.InvokeAsync(() =>
        {
            if (_openWindow is not null)
            {
                _openView?.SelectTarget(targetKey);
                if (_openWindow.WindowState == WindowState.Minimized)
                    _openWindow.WindowState = WindowState.Normal;
                _openWindow.Activate();
                return;
            }

            var view = new SettingsView(
                catalog,
                manifests,
                contributions,
                localization,
                ui,
                product);
            if (!string.IsNullOrWhiteSpace(targetKey))
                view.SelectTarget(targetKey);

            var options = new DialogOptions
            {
                Title = localization[L10n.ToolWindowSettings],
                SingleInstanceKey = SingleInstanceKey,
                SizePreset = DialogSizePreset.Large,
                Width = 900,
                Height = 640,
                MinWidth = 740,
                MinHeight = 500,
                CanResize = true,
                Padding = new Thickness(0),
                AlwaysShowFooterBorder = true,
                InitialFocusTarget = view.InitialFocusTarget,
                Buttons = DialogButton.OK,
                OkButtonText = localization[L10n.CommonClose],
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };

            var window = dialogs.ShowStandard(view, options: options);
            window.ClosingGuard = () => view.CanCloseAsync();
            _openWindow = window;
            _openView = view;

            var cultureSub = localization.Culture.Skip(1).Subscribe(
                ui.OnUi<System.Globalization.CultureInfo>(_ =>
                {
                    if (ReferenceEquals(_openWindow, window))
                    {
                        window.Title = localization[L10n.ToolWindowSettings];
                        window.Footer.OkButtonText = localization[L10n.CommonClose];
                    }
                }));

            window.Closed += (_, _) =>
            {
                cultureSub.Dispose();
                _openWindow = null;
                _openView = null;
                view.Dispose();
            };
        }).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_openWindow is not { } window)
            return;

        _openWindow = null;
        _openView = null;
        ui.Post(() =>
        {
            try
            {
                window.ClosingGuard = null;
                window.Close();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
            }
        });
    }
}

internal sealed partial class SettingsCommands(SettingsDialogLauncher settingsDialog)
{
    [RelayCommand]
    public Task OpenAsync(CancellationToken ct) =>
        settingsDialog.ShowOrActivateAsync(cancellationToken: ct);
}
