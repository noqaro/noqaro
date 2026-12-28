using System.ComponentModel;

namespace Noqaro.Jewel.Controls;

public enum DialogResult
{
    None,
    OK,
    Cancel,
    Apply,
    Yes,
    No,
}

public enum DialogButton
{
    None,
    OK,
    OKCancel,
    OKCancelApply,
    YesNo,
    YesNoCancel,
}

public enum DialogSizePreset
{
    Auto,
    Small,
    Medium,
    Large,
}

public enum DialogMode
{
    None,
    Info,
    Question,
    Warning,
    Error,
}

public interface IDialogContext
{
    void Close();
    event EventHandler<object?>? RequestClose;
}

public readonly record struct DialogValidationIssue(
    string Message,
    string? TargetName = null,
    OutlineKind Severity = OutlineKind.Error);

public interface IDialogValidatable : INotifyPropertyChanged
{
    DialogValidationIssue? Validate();
}

public interface IAsyncDialogValidatable
{
    Task<DialogValidationIssue?> ValidateAsync(CancellationToken cancellationToken = default);
}

public interface IDialogApplicable
{
    bool CanApply { get; }
    Task ApplyAsync();
    event EventHandler? CanApplyChanged;
}
