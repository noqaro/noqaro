using Avalonia;
using Avalonia.Controls;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed partial class TerminalView : UserControl
{
    public TerminalView()
    {
        InitializeComponent();
        AttachedToVisualTree += OnAttached;
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) =>
        Surface.FocusTerminal();
}
