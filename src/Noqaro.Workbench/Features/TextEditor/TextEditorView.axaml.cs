using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using R3;

namespace Noqaro.Workbench.Features.TextEditor;

public partial class TextEditorView : UserControl
{
    private IDisposable? _focusSub;
    private IDisposable? _goToLineSub;

    public TextEditorView()
    {
        InitializeComponent();
        GoToLineBox.KeyDown += OnGoToLineKeyDown;
        GoToLineBox.LostFocus += OnGoToLineLostFocus;
    }

    internal Noqaro.Controls.Editor.EditorView Editor => EditorControl;
    internal Button EncodingStatusButton => EncodingButton;
    internal Button IndentationStatusButton => IndentationButton;
    internal Button CaretButton => CaretStatusButton;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        RebindSession();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RebindSession();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UnbindSession();
        base.OnDetachedFromVisualTree(e);
    }

    private void RebindSession()
    {
        UnbindSession();
        if (DataContext is not TextEditorSession session)
            return;

        _focusSub = session.FocusRequested.Subscribe(_ => EditorControl.FocusSurface());
        _goToLineSub = session.GoToLineOpened.Subscribe(_ =>
            Dispatcher.UIThread.Post(
                () =>
                {
                    GoToLineBox.Focus();
                    GoToLineBox.SelectAll();
                },
                DispatcherPriority.Input));
    }

    private void UnbindSession()
    {
        _focusSub?.Dispose();
        _focusSub = null;
        _goToLineSub?.Dispose();
        _goToLineSub = null;
    }

    private void OnGoToLineKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TextEditorSession session)
            return;

        switch (e.Key)
        {
            case Key.Enter:
                session.CommitGoToLineCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                session.CloseGoToLineCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OnGoToLineLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        (DataContext as TextEditorSession)?.DismissGoToLine();
}
