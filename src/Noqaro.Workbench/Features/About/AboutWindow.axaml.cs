using Avalonia.Interactivity;
using Noqaro.Workbench.Runtime;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.About;

public partial class AboutWindow : DecoratedWindow
{
    public AboutWindow()
    {
        InitializeComponent();
    }

    internal AboutWindow(WorkbenchProductInfoProvider productInfo, ILocalization localization) : this()
    {
        DataContext = new AboutViewModel(productInfo, localization);
    }

    private void OnCopyInfoClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AboutViewModel vm &&
            GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, vm.FormatDiagnosticSummary()).ObserveBackground();
        }
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
