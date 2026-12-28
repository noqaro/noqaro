using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Noqaro.Jewel.Assists;

namespace Noqaro.Jewel.Controls;

public class DialogWindow : DecoratedWindow
{
    private IDialogContext? _dialogContext;
    private IDialogValidatable? _validatable;
    private Control? _lastInvalidTarget;

    public DialogWindow()
    {
        TitleBarMode = TitleBarMode.Auto;
        TitleBarHeight = 36;
        IsMinimizeButtonVisible = false;
        IsMaximizeButtonVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    protected override Type StyleKeyOverride => typeof(DialogWindow);

    internal object? CloseResult { get; private set; }

    protected virtual bool CanCloseOnEscape => IsCloseButtonVisible;

    public new void Close(object? dialogResult)
    {
        CloseResult = dialogResult;
        base.Close(dialogResult);
    }

    public InputElement? InitialFocusTarget { get; set; }

    protected virtual void OnValidationUpdated(DialogValidationIssue? issue)
    {
        var target = FindValidationTarget(issue?.TargetName);
        if (_lastInvalidTarget is not null && !ReferenceEquals(_lastInvalidTarget, target))
        {
            OutlineAssist.SetOutline(_lastInvalidTarget, OutlineKind.None);
            OutlineAssist.SetValidationMessage(_lastInvalidTarget, null);
            _lastInvalidTarget = null;
        }

        if (issue is { } val && target is not null)
        {
            OutlineAssist.SetOutline(target, val.Severity);
            OutlineAssist.SetValidationMessage(target, val.Message);
            _lastInvalidTarget = target;
        }
    }

    private Control? FindValidationTarget(string? targetName)
    {
        if (string.IsNullOrEmpty(targetName))
            return null;

        if (Content is Control contentControl)
        {
            if (string.Equals(contentControl.Name, targetName, StringComparison.Ordinal))
                return contentControl;

            var inContent = contentControl.GetVisualDescendants()
                .OfType<Control>()
                .FirstOrDefault(c => string.Equals(c.Name, targetName, StringComparison.Ordinal));
            if (inContent is not null)
                return inContent;
        }

        return this.GetVisualDescendants()
            .OfType<Control>()
            .FirstOrDefault(c => string.Equals(c.Name, targetName, StringComparison.Ordinal));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CanResizeProperty)
        {
            IsMaximizeButtonVisible = CanResize;
        }
        else if (change.Property == DataContextProperty)
        {
            DetachContext();
            AttachContext(DataContext);
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Revalidate();
        FocusInitialControl();
    }

    protected override void OnClosed(EventArgs e)
    {
        DetachContext();
        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && CanCloseOnEscape)
        {
            OnCloseButtonClick();
            e.Handled = true;
        }
    }

    protected override void OnCloseButtonClick()
    {
        if (_dialogContext is not null)
        {
            _dialogContext.Close();
        }
        else
        {
            Close(null);
        }
    }

    private void AttachContext(object? context)
    {
        if (context is IDialogContext dialogContext)
        {
            _dialogContext = dialogContext;
            _dialogContext.RequestClose += OnContextRequestClose;
        }

        if (context is IDialogValidatable validatable)
        {
            _validatable = validatable;
            _validatable.PropertyChanged += OnValidatablePropertyChanged;
            Revalidate();
        }
    }

    private void DetachContext()
    {
        if (_dialogContext is not null)
        {
            _dialogContext.RequestClose -= OnContextRequestClose;
            _dialogContext = null;
        }

        if (_validatable is not null)
        {
            _validatable.PropertyChanged -= OnValidatablePropertyChanged;
            _validatable = null;
        }
    }

    private void OnContextRequestClose(object? sender, object? result) => Close(result);

    private void OnValidatablePropertyChanged(object? sender, PropertyChangedEventArgs e) => Revalidate();

    protected void Revalidate() => OnValidationUpdated(_validatable?.Validate());

    protected virtual void FocusInitialControl()
    {
        if (InitialFocusTarget is { Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true } explicitTarget)
        {
            explicitTarget.Focus(NavigationMethod.Unspecified);
            return;
        }

        var content = this.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault(p => p.Name == "PART_ContentPresenter");
        var target = content?.GetVisualDescendants()
            .OfType<InputElement>()
            .FirstOrDefault(static e => e.Focusable && e.IsEffectivelyEnabled && e.IsEffectivelyVisible);
        if (target is not null)
        {
            target.Focus(NavigationMethod.Unspecified);
            return;
        }

        FocusFallbackButton();
    }

    protected virtual void FocusFallbackButton()
    {
        var footerPresenter = this.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault(p => p.Name == "PART_FooterPresenter");
        var scope = (Visual?)footerPresenter ?? this;
        var buttons = scope.GetVisualDescendants()
            .OfType<Button>()
            .Where(static b => b.Focusable
                && b.IsEffectivelyEnabled
                && b.IsEffectivelyVisible
                && b.Name is not ("PART_MinimizeButton" or "PART_MaximizeButton" or "PART_CloseButton"))
            .ToList();
        var fallback = buttons.FirstOrDefault(static b => b.IsDefault)
            ?? buttons.FirstOrDefault();
        fallback?.Focus(NavigationMethod.Unspecified);
    }
}

public class StandardDialogWindow : DialogWindow
{
    public static readonly StyledProperty<DialogButton> ButtonsProperty =
        DialogFooter.ButtonsProperty.AddOwner<StandardDialogWindow>();

    public static readonly StyledProperty<DialogMode> ModeProperty =
        DialogFooter.ModeProperty.AddOwner<StandardDialogWindow>();

    public static readonly StyledProperty<bool> AlwaysShowFooterBorderProperty =
        AvaloniaProperty.Register<StandardDialogWindow, bool>(nameof(AlwaysShowFooterBorder));

    private readonly DialogFooter _footer;
    private IDialogApplicable? _applicable;
    private ScrollViewer? _scrollViewer;
    private bool _isApplying;

    public StandardDialogWindow()
    {
        _footer = new DialogFooter
        {
            [!DialogFooter.ButtonsProperty] = this[!ButtonsProperty],
            [!DialogFooter.ModeProperty] = this[!ModeProperty],
        };
        _footer.ResultSelected += OnFooterResultSelected;
        FooterContent = _footer;
    }

    protected override Type StyleKeyOverride => typeof(StandardDialogWindow);

    protected override bool CanCloseOnEscape => IsCloseButtonVisible || _footer.GetCloseResult() is not null;

    public DialogFooter Footer => _footer;

    public DialogButton Buttons
    {
        get => GetValue(ButtonsProperty);
        set => SetValue(ButtonsProperty, value);
    }

    public DialogMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public bool AlwaysShowFooterBorder
    {
        get => GetValue(AlwaysShowFooterBorderProperty);
        set => SetValue(AlwaysShowFooterBorderProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer.PropertyChanged -= OnScrollViewerPropertyChanged;
        }

        base.OnApplyTemplate(e);
        _scrollViewer = e.NameScope.Find<ScrollViewer>("PART_DialogScrollViewer");
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged += OnScrollChanged;
            _scrollViewer.PropertyChanged += OnScrollViewerPropertyChanged;
            UpdateFooterBorder();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataContextProperty)
        {
            if (_applicable is not null)
            {
                _applicable.CanApplyChanged -= OnCanApplyChanged;
                _applicable = null;
            }

            if (DataContext is IDialogApplicable applicable)
            {
                _applicable = applicable;
                _applicable.CanApplyChanged += OnCanApplyChanged;
                SyncApplyState();
            }
            else
            {
                _footer.IsApplyEnabled = false;
            }
        }
        else if (change.Property == AlwaysShowFooterBorderProperty)
        {
            UpdateFooterBorder();
        }
    }

    protected override void OnValidationUpdated(DialogValidationIssue? issue)
    {
        base.OnValidationUpdated(issue);
        _footer.IsPrimaryEnabled = issue is not { Severity: OutlineKind.Error };
        SyncApplyState();
    }

    protected override void OnCloseButtonClick()
    {
        if (DataContext is IDialogContext context)
        {
            context.Close();
        }
        else
        {
            Close(DialogFooter.GetCloseResult(Buttons));
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_applicable is not null)
        {
            _applicable.CanApplyChanged -= OnCanApplyChanged;
            _applicable = null;
        }

        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer.PropertyChanged -= OnScrollViewerPropertyChanged;
            _scrollViewer = null;
        }

        base.OnClosed(e);
    }

    protected override void FocusFallbackButton()
    {
        if (_footer.GetPreferredFocusButton() is { } preferred)
        {
            preferred.Focus(NavigationMethod.Unspecified);
            return;
        }

        base.FocusFallbackButton();
    }

    private void OnFooterResultSelected(object? sender, DialogResult result) =>
        _ = HandleFooterResultSelectedAsync(result);

    private async Task HandleFooterResultSelectedAsync(DialogResult result)
    {
        if (_isApplying)
        {
            return;
        }

        if (result == DialogResult.Apply)
        {
            if (_applicable is not null && _footer.IsPrimaryEnabled && _applicable.CanApply)
            {
                _isApplying = true;
                try
                {
                    await _applicable.ApplyAsync();
                }
                finally
                {
                    _isApplying = false;
                    SyncApplyState();
                }
            }

            return;
        }

        if (result is DialogResult.OK or DialogResult.Yes && DataContext is IAsyncDialogValidatable asyncValidatable)
        {
            _isApplying = true;
            _footer.IsPrimaryEnabled = false;
            _footer.IsApplyEnabled = false;
            try
            {
                var issue = await asyncValidatable.ValidateAsync();
                base.OnValidationUpdated(issue);
                if (issue is { Severity: OutlineKind.Error })
                {
                    return;
                }
            }
            finally
            {
                _isApplying = false;
                _footer.IsPrimaryEnabled = DataContext is not IDialogValidatable syncValidatable
                    || syncValidatable.Validate() is not { Severity: OutlineKind.Error };
                SyncApplyState();
            }
        }

        if (result is DialogResult.OK or DialogResult.Yes && _applicable is not null && _applicable.CanApply)
        {
            _isApplying = true;
            try
            {
                await _applicable.ApplyAsync();
            }
            finally
            {
                _isApplying = false;
                SyncApplyState();
            }
        }

        Close(result);
    }

    private void OnCanApplyChanged(object? sender, EventArgs e) => SyncApplyState();

    private void SyncApplyState() =>
        _footer.IsApplyEnabled = _footer.IsPrimaryEnabled && (_applicable?.CanApply ?? false);

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e) => UpdateFooterBorder();

    private void OnScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty)
        {
            UpdateFooterBorder();
        }
    }

    private void UpdateFooterBorder()
    {
        if (AlwaysShowFooterBorder)
        {
            _footer.ShowTopBorder = true;
            return;
        }

        if (_scrollViewer is null)
        {
            return;
        }

        _footer.ShowTopBorder = _scrollViewer.Extent.Height > _scrollViewer.Viewport.Height + 0.5;
    }
}
