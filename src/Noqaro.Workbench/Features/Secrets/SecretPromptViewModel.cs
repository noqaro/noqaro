using CommunityToolkit.Mvvm.ComponentModel;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Secrets;

namespace Noqaro.Workbench.Features.Secrets;

internal sealed partial class SecretPromptViewModel : ObservableObject, IVaultSheetViewModel, IDialogValidatable
{
    public const string SecretInputTarget = "SecretInputBox";

    private readonly ILocalization _localization;

    public SecretPromptViewModel(SecretInputPromptContext context, ILocalization localization)
    {
        _localization = localization;
        SheetTitle = context.Prompt.Title;
        SheetDescription = context.Prompt.Description;
        AntiPhishingPhrase = context.AntiPhishingPhrase;
        ExtensionDisplayName = context.ExtensionDisplayName;
        KeyName = context.Key.LocalName;
        Placeholder = context.Prompt.Placeholder ?? localization[L10n.SecretPromptPlaceholder];
        ConfirmButtonText = context.Prompt.ConfirmButtonText ?? localization[L10n.SecretPromptConfirm];
    }

    public string SheetTitle { get; }
    public string SheetDescription { get; }
    public bool HasSheetDescription => !string.IsNullOrWhiteSpace(SheetDescription);
    public string AntiPhishingPhrase { get; }
    public string ExtensionDisplayName { get; }
    public string KeyName { get; }
    public string Placeholder { get; }
    public string ConfirmButtonText { get; }
    public string InitialFocusTargetName => SecretInputTarget;

    [ObservableProperty]
    public partial string SecretInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool RevealInput { get; set; }

    public DialogValidationIssue? Validate() =>
        string.IsNullOrEmpty(SecretInput)
            ? new DialogValidationIssue(_localization[L10n.SecretPromptEmptyError], SecretInputTarget)
            : null;
}
