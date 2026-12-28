using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Noqaro.Workbench.Features.Secrets;

internal sealed partial class VaultDialogContent : UserControl
{
    public VaultDialogContent()
    {
        InitializeComponent();
        AttachedToVisualTree += OnAttachedToVisualTree;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (DataContext is not IVaultSheetViewModel { InitialFocusTargetName: { Length: > 0 } targetName })
            return;

        Dispatcher.UIThread.Post(() =>
        {
            var target = BodyHost.GetVisualDescendants()
                .OfType<Control>()
                .FirstOrDefault(c => string.Equals(c.Name, targetName, StringComparison.Ordinal));
            if (target is InputElement input)
                input.Focus(NavigationMethod.Unspecified);
        }, DispatcherPriority.Loaded);
    }
}
