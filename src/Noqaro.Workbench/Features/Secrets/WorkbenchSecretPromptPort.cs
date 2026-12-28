using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.Secrets;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.Secrets;

internal sealed class WorkbenchSecretPromptPort(
    WorkbenchWindowHost windowHost,
    IDialogs userDialogs,
    ILocalization localization,
    IUiDispatcher ui) : ISecretPromptPort
{
    private static readonly Color VaultTitleBarGradientStart = Color.Parse("#383574F0");

    public async Task<string?> PromptSecretAsync(
        SecretInputPromptContext context,
        CancellationToken cancellationToken = default)
    {
        var vm = new SecretPromptViewModel(context, localization);
        var confirmed = await ShowVaultDialogAsync(vm, leftFooterContent: null, cancellationToken).ConfigureAwait(false);
        return confirmed ? vm.SecretInput : null;
    }

    public async Task<(string MasterPassword, string AntiPhishingPhrase)?> PromptCreateMasterPasswordAsync(
        CancellationToken cancellationToken = default)
    {
        var vm = new CreateMasterPasswordViewModel(localization);
        var confirmed = await ShowVaultDialogAsync(vm, leftFooterContent: null, cancellationToken).ConfigureAwait(false);
        return confirmed ? (vm.Password, vm.PhraseInput.Trim()) : null;
    }

    public async Task<bool> PromptUnlockVaultAsync(
        VaultUnlockContext context,
        Func<VaultUnlockAttempt, CancellationToken, Task<VaultUnlockAttemptResult>> tryUnlock,
        Func<CancellationToken, Task<bool>> resetVault,
        CancellationToken cancellationToken = default)
    {
        var vm = new UnlockVaultViewModel(context, tryUnlock, resetVault, userDialogs, localization);
        var forgotLink = new HyperlinkButton
        {
            Content = localization[L10n.VaultUnlockForgotMasterLink],
            Command = vm.ForgotMasterPasswordCommand,
            DataContext = vm
        };

        return await ShowVaultDialogAsync(vm, leftFooterContent: forgotLink, cancellationToken).ConfigureAwait(false);
    }

    public async Task<(string CurrentPassword, string NewPassword)?> PromptChangeMasterPasswordAsync(
        string antiPhishingPhrase,
        Func<string, CancellationToken, Task<bool>> verifyCurrentPassword,
        CancellationToken cancellationToken = default)
    {
        var vm = new ChangeMasterPasswordViewModel(antiPhishingPhrase, verifyCurrentPassword, localization);
        var confirmed = await ShowVaultDialogAsync(vm, leftFooterContent: null, cancellationToken).ConfigureAwait(false);
        return confirmed ? (vm.CurrentPassword, vm.NewPassword) : null;
    }

    public async Task<(string Pin, bool PersistAcrossRestarts)?> PromptSetPinAsync(
        string antiPhishingPhrase,
        bool initialPersistAcrossRestarts,
        CancellationToken cancellationToken = default)
    {
        var vm = new SetPinViewModel(antiPhishingPhrase, initialPersistAcrossRestarts, localization);
        var confirmed = await ShowVaultDialogAsync(vm, leftFooterContent: null, cancellationToken).ConfigureAwait(false);
        return confirmed ? (vm.Pin, vm.PersistPin) : null;
    }

    public async Task<string?> PromptEditAntiPhishingPhraseAsync(
        string currentPhrase,
        CancellationToken cancellationToken = default)
    {
        var vm = new EditAntiPhishingPhraseViewModel(currentPhrase, localization);
        var confirmed = await ShowVaultDialogAsync(vm, leftFooterContent: null, cancellationToken).ConfigureAwait(false);
        return confirmed ? vm.PhraseInput.Trim() : null;
    }

    private async Task<bool> ShowVaultDialogAsync(
        IVaultSheetViewModel viewModel,
        object? leftFooterContent,
        CancellationToken cancellationToken)
    {
        if (windowHost.Window is null)
            return false;

        cancellationToken.ThrowIfCancellationRequested();

        return await ui.InvokeAsync(async () =>
        {
            var owner = ResolveActiveOwnerWindow();
            if (owner is null)
                return false;

            var options = new DialogOptions
            {
                Title = viewModel.SheetTitle,
                Buttons = DialogButton.OKCancel,
                OkButtonText = viewModel.ConfirmButtonText,
                CancelButtonText = localization[L10n.CommonCancel],
                LeftFooterContent = leftFooterContent,
                AlwaysShowFooterBorder = true,
                CanResize = false,
                ShowInTaskbar = false,
                StartupLocation = WindowStartupLocation.CenterOwner,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                TitleBarGradientStartColor = VaultTitleBarGradientStart,
                TitleBarLeftContent = new Icon
                {
                    Key = AllIconsKeys.General.Locked,
                    IconSize = 14,
                    Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                },
                TitleBarRightContent = viewModel.HasAntiPhishingPhrase
                    ? BuildPhraseBadge(viewModel.AntiPhishingPhrase)
                    : null
            };

            var result = await Dialog.ShowStandardAsync(new VaultDialogContent(), viewModel, owner, options);
            return result == DialogResult.OK;
        }).ConfigureAwait(false);
    }

    private Control BuildPhraseBadge(string phrase) =>
        new Badge
        {
            Classes = { "blue-secondary", "square" },
            Text = $"{localization[L10n.VaultPhraseBadgePrefix]}  {phrase}",
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };

    private Window? ResolveActiveOwnerWindow()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var active = desktop.Windows.LastOrDefault(static w => w.IsVisible && w.IsActive);
            if (active is not null)
                return active;
        }

        return windowHost.Window;
    }
}
