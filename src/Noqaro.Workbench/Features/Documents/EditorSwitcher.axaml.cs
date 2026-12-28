using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.ToolWindows;

namespace Noqaro.Workbench.Editors;

public partial class EditorSwitcher : UserControl
{
    public EditorSwitcher() => InitializeComponent();

    private void OnEditorDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is EditorSwitcherViewModel model && e.Source is Control control &&
            control.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is WorkbenchTab editor)
        {
            model.SelectedEditor = editor;
            model.Commit();
            e.Handled = true;
        }
    }

    private void OnToolWindowTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is EditorSwitcherViewModel model && e.Source is Control control &&
            control.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is ToolWindowItemViewModel tool)
        {
            model.ActivateToolWindowAsync(tool).ObserveBackground();
            e.Handled = true;
        }
    }
}
