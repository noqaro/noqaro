using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;

namespace Noqaro.Workbench.Features.Secrets;

internal interface IVaultSheetViewModel
{
    string SheetTitle { get; }
    string SheetDescription { get; }
    bool HasSheetDescription => !string.IsNullOrWhiteSpace(SheetDescription);
    string AntiPhishingPhrase { get; }
    bool HasAntiPhishingPhrase => !string.IsNullOrWhiteSpace(AntiPhishingPhrase);
    string ConfirmButtonText { get; }
    string? InitialFocusTargetName { get; }
}

internal sealed partial class CreateMasterPasswordViewModel(ILocalization localization)
    : ObservableObject, IVaultSheetViewModel, IDialogValidatable
{
    public const string PasswordTarget = "CreateMasterPasswordBox";
    public const string ConfirmTarget = "CreateMasterConfirmBox";
    public const string PhraseTarget = "CreateAntiPhishingPhraseBox";

    public string SheetTitle => localization[L10n.VaultCreateMasterTitle];
    public string SheetDescription => localization[L10n.VaultCreateMasterWarning];
    public string AntiPhishingPhrase => string.Empty;
    public string ConfirmButtonText => localization[L10n.VaultCreateMasterConfirm];
    public string InitialFocusTargetName => PasswordTarget;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PhraseInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool RevealInput { get; set; }

    public DialogValidationIssue? Validate()
    {
        if (Password.Length < VaultSpec.MinMasterPasswordLength)
        {
            return new DialogValidationIssue(
                localization.Format(L10n.VaultErrorPasswordTooShort, ("min", VaultSpec.MinMasterPasswordLength)),
                PasswordTarget);
        }

        if (!string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
            return new DialogValidationIssue(localization[L10n.VaultErrorPasswordMismatch], ConfirmTarget);

        if (!VaultSpec.IsValidAntiPhishingPhrase(PhraseInput))
            return new DialogValidationIssue(localization[L10n.VaultErrorPhraseInvalid], PhraseTarget);

        return null;
    }
}

internal sealed partial class UnlockVaultViewModel
    : ObservableObject, IVaultSheetViewModel, IDialogContext, IDialogValidatable, IAsyncDialogValidatable
{
    public const string InputTarget = "UnlockInputBox";

    private readonly ILocalization _localization;
    private readonly IDialogs _dialogs;
    private readonly Func<VaultUnlockAttempt, CancellationToken, Task<VaultUnlockAttemptResult>> _tryUnlock;
    private readonly Func<CancellationToken, Task<bool>> _resetVault;

    public UnlockVaultViewModel(
        VaultUnlockContext context,
        Func<VaultUnlockAttempt, CancellationToken, Task<VaultUnlockAttemptResult>> tryUnlock,
        Func<CancellationToken, Task<bool>> resetVault,
        IDialogs dialogs,
        ILocalization localization)
    {
        _tryUnlock = tryUnlock;
        _resetVault = resetVault;
        _dialogs = dialogs;
        _localization = localization;
        AntiPhishingPhrase = context.AntiPhishingPhrase;
        RequestingExtensionDisplayName = context.RequestingExtensionDisplayName;
        CanUsePin = context.CanUsePin;
        SelectedModeIndex = context.CanUsePin ? 0 : 1;
    }

    public event EventHandler<object?>? RequestClose;

    public void Close() => RequestClose?.Invoke(this, DialogResult.Cancel);

    public string SheetTitle => _localization[L10n.VaultUnlockTitle];
    public string SheetDescription => _localization[UsingPin ? L10n.VaultUnlockPinHint : L10n.VaultUnlockDescription];
    public string AntiPhishingPhrase { get; }
    public string? RequestingExtensionDisplayName { get; }
    public bool HasRequestingExtension => !string.IsNullOrWhiteSpace(RequestingExtensionDisplayName);
    public string ConfirmButtonText => _localization[L10n.VaultUnlockConfirm];
    public string InitialFocusTargetName => InputTarget;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsingPin))]
    [NotifyPropertyChangedFor(nameof(SheetDescription))]
    [NotifyPropertyChangedFor(nameof(InputLabel))]
    [NotifyPropertyChangedFor(nameof(InputPlaceholder))]
    public partial bool CanUsePin { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsingPin))]
    [NotifyPropertyChangedFor(nameof(SheetDescription))]
    [NotifyPropertyChangedFor(nameof(InputLabel))]
    [NotifyPropertyChangedFor(nameof(InputPlaceholder))]
    public partial int SelectedModeIndex { get; set; }

    public bool UsingPin => CanUsePin && SelectedModeIndex == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarningBanner))]
    public partial string WarningBannerText { get; private set; } = string.Empty;

    public bool HasWarningBanner => !string.IsNullOrWhiteSpace(WarningBannerText);

    public string InputLabel => _localization[UsingPin ? L10n.VaultDialogPinLabel : L10n.VaultDialogMasterPasswordLabel];
    public string InputPlaceholder => _localization[UsingPin ? L10n.VaultDialogPinPlaceholder : L10n.VaultDialogMasterPasswordPlaceholder];

    [ObservableProperty]
    public partial string Input { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool RevealInput { get; set; }

    partial void OnSelectedModeIndexChanged(int value)
    {
        Input = string.Empty;
    }

    public DialogValidationIssue? Validate() =>
        string.IsNullOrEmpty(Input)
            ? new DialogValidationIssue(
                _localization[UsingPin ? L10n.VaultDialogPinPlaceholder : L10n.VaultDialogMasterPasswordPlaceholder],
                InputTarget)
            : null;

    public async Task<DialogValidationIssue?> ValidateAsync(CancellationToken cancellationToken = default)
    {
        if (Validate() is { } syncIssue)
            return syncIssue;

        var usedPin = UsingPin;
        var attempt = new VaultUnlockAttempt(Input, usedPin);
        var result = await _tryUnlock(attempt, cancellationToken);
        return result switch
        {
            VaultUnlocked => null,
            VaultWrongPin wrongPin => RejectWrongPin(wrongPin.RemainingAttempts),
            VaultPinRevoked => RejectPinRevoked(),
            VaultWrongMasterPassword => RejectWrongMasterPassword()
        };

        DialogValidationIssue RejectWrongPin(int remainingAttempts)
        {
            Input = string.Empty;
            return new DialogValidationIssue(
                _localization.Format(L10n.VaultErrorWrongPinRemaining, ("remaining", remainingAttempts)),
                InputTarget);
        }

        DialogValidationIssue RejectPinRevoked()
        {
            CanUsePin = false;
            SelectedModeIndex = 1;
            Input = string.Empty;
            WarningBannerText = _localization[L10n.VaultUnlockPinRevokedWarning];
            return new DialogValidationIssue(_localization[L10n.VaultUnlockPinRevokedWarning], InputTarget);
        }

        DialogValidationIssue RejectWrongMasterPassword()
        {
            Input = string.Empty;
            return new DialogValidationIssue(_localization[L10n.VaultErrorWrongMasterPassword], InputTarget);
        }
    }

    [RelayCommand]
    private async Task ForgotMasterPasswordAsync()
    {
        var confirmed = await _dialogs.ConfirmAsync(
            _localization[L10n.VaultResetConfirmMessage],
            _localization[L10n.VaultResetConfirmTitle],
            _localization[L10n.VaultResetConfirmButton],
            _localization[L10n.CommonCancel]);

        if (!confirmed)
            return;

        await _resetVault(CancellationToken.None);
        Close();
    }
}

internal sealed partial class ChangeMasterPasswordViewModel(
    string antiPhishingPhrase,
    Func<string, CancellationToken, Task<bool>> verifyCurrentPassword,
    ILocalization localization) : ObservableObject, IVaultSheetViewModel, IDialogValidatable, IAsyncDialogValidatable
{
    public const string CurrentTarget = "ChangeCurrentPasswordBox";
    public const string NewTarget = "ChangeNewPasswordBox";
    public const string ConfirmTarget = "ChangeConfirmPasswordBox";

    public string SheetTitle => localization[L10n.VaultChangeMasterTitle];
    public string SheetDescription => localization[L10n.VaultChangeMasterDescription];
    public string AntiPhishingPhrase { get; } = antiPhishingPhrase;
    public string ConfirmButtonText => localization[L10n.VaultChangeMasterConfirm];
    public string InitialFocusTargetName => CurrentTarget;

    [ObservableProperty]
    public partial string CurrentPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool RevealInput { get; set; }

    public DialogValidationIssue? Validate()
    {
        if (string.IsNullOrEmpty(CurrentPassword))
            return new DialogValidationIssue(localization[L10n.VaultDialogCurrentPasswordPlaceholder], CurrentTarget);

        if (NewPassword.Length < VaultSpec.MinMasterPasswordLength)
        {
            return new DialogValidationIssue(
                localization.Format(L10n.VaultErrorPasswordTooShort, ("min", VaultSpec.MinMasterPasswordLength)),
                NewTarget);
        }

        if (!string.Equals(NewPassword, ConfirmPassword, StringComparison.Ordinal))
            return new DialogValidationIssue(localization[L10n.VaultErrorPasswordMismatch], ConfirmTarget);

        return null;
    }

    public async Task<DialogValidationIssue?> ValidateAsync(CancellationToken cancellationToken = default)
    {
        if (Validate() is { } syncIssue)
            return syncIssue;

        var ok = await verifyCurrentPassword(CurrentPassword, cancellationToken);
        if (!ok)
        {
            CurrentPassword = string.Empty;
            return new DialogValidationIssue(localization[L10n.VaultErrorWrongCurrentPassword], CurrentTarget);
        }

        return null;
    }
}

internal sealed partial class SetPinViewModel(
    string antiPhishingPhrase,
    bool initialPersistAcrossRestarts,
    ILocalization localization) : ObservableObject, IVaultSheetViewModel, IDialogValidatable
{
    public const string PinTarget = "SetPinBox";
    public const string ConfirmTarget = "SetPinConfirmBox";

    public string SheetTitle => localization[L10n.VaultSetPinTitle];
    public string SheetDescription => localization[L10n.VaultSetPinDescription];
    public string AntiPhishingPhrase { get; } = antiPhishingPhrase;
    public string ConfirmButtonText => localization[L10n.VaultSetPinConfirm];
    public string InitialFocusTargetName => PinTarget;

    [ObservableProperty]
    public partial string Pin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmPin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool PersistPin { get; set; } = initialPersistAcrossRestarts;

    [ObservableProperty]
    public partial bool RevealInput { get; set; }

    public DialogValidationIssue? Validate()
    {
        if (Pin.Length < VaultSpec.MinPinLength || Pin.Length > VaultSpec.MaxPinLength)
        {
            return new DialogValidationIssue(
                localization.Format(L10n.VaultErrorPinLength, ("min", VaultSpec.MinPinLength), ("max", VaultSpec.MaxPinLength)),
                PinTarget);
        }

        if (!string.Equals(Pin, ConfirmPin, StringComparison.Ordinal))
            return new DialogValidationIssue(localization[L10n.VaultErrorPinMismatch], ConfirmTarget);

        return null;
    }
}

internal sealed partial class EditAntiPhishingPhraseViewModel(
    string currentPhrase,
    ILocalization localization) : ObservableObject, IVaultSheetViewModel, IDialogValidatable
{
    public const string PhraseTarget = "EditAntiPhishingPhraseBox";

    public string SheetTitle => localization[L10n.VaultEditPhraseTitle];
    public string SheetDescription => localization[L10n.VaultEditPhraseDescription];
    public string AntiPhishingPhrase { get; } = currentPhrase;
    public string ConfirmButtonText => localization[L10n.CommonSave];
    public string InitialFocusTargetName => PhraseTarget;

    [ObservableProperty]
    public partial string PhraseInput { get; set; } = currentPhrase;

    public DialogValidationIssue? Validate() =>
        VaultSpec.IsValidAntiPhishingPhrase(PhraseInput)
            ? null
            : new DialogValidationIssue(localization[L10n.VaultErrorPhraseInvalid], PhraseTarget);
}
