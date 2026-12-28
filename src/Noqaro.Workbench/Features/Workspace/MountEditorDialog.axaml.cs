using Avalonia.Controls;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed partial class MountEditorDialog : UserControl
{
    public MountEditorDialog()
    {
        InitializeComponent();
    }

    internal Control InitialFocusTarget => SourceBox;
}
