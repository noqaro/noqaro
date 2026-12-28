using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed partial class TerminalSurfaceView : UserControl
{
    private static readonly SolidColorBrush[] DarkPalette =
    [
        new(Color.Parse("#1E1F22")), // 0  Default Background / Black
        new(Color.Parse("#F75464")), // 1  Red
        new(Color.Parse("#6AAB73")), // 2  Green
        new(Color.Parse("#E0B057")), // 3  Yellow
        new(Color.Parse("#56A8F5")), // 4  Blue
        new(Color.Parse("#C77DBB")), // 5  Magenta
        new(Color.Parse("#2AACB8")), // 6  Cyan
        new(Color.Parse("#BCBEC4")), // 7  White
        new(Color.Parse("#6F737A")), // 8  Bright Black
        new(Color.Parse("#FF7A85")), // 9  Bright Red
        new(Color.Parse("#85C98E")), // 10 Bright Green
        new(Color.Parse("#F2C97D")), // 11 Bright Yellow
        new(Color.Parse("#7AB8FF")), // 12 Bright Blue
        new(Color.Parse("#DF99D4")), // 13 Bright Magenta
        new(Color.Parse("#56CDD8")), // 14 Bright Cyan
        new(Color.Parse("#DFE1E5")), // 15 Default Foreground / Bright White
    ];

    private static readonly SolidColorBrush[] LightPalette =
    [
        new(Color.Parse("#FFFFFF")), // 0  Default Background / White
        new(Color.Parse("#C93B48")), // 1  Red
        new(Color.Parse("#237A3A")), // 2  Green
        new(Color.Parse("#9C6A00")), // 3  Yellow
        new(Color.Parse("#1D63D5")), // 4  Blue
        new(Color.Parse("#8F3EA3")), // 5  Magenta
        new(Color.Parse("#0E7C86")), // 6  Cyan
        new(Color.Parse("#5A5D66")), // 7  White
        new(Color.Parse("#818594")), // 8  Bright Black
        new(Color.Parse("#E04654")), // 9  Bright Red
        new(Color.Parse("#2E964A")), // 10 Bright Green
        new(Color.Parse("#B87D00")), // 11 Bright Yellow
        new(Color.Parse("#3574F0")), // 12 Bright Blue
        new(Color.Parse("#A84EC0")), // 13 Bright Magenta
        new(Color.Parse("#1298A4")), // 14 Bright Cyan
        new(Color.Parse("#1E1F22")), // 15 Default Foreground
    ];

    private static readonly SolidColorBrush DarkCaret = new(Color.Parse("#CED0D6"));
    private static readonly SolidColorBrush LightCaret = new(Color.Parse("#1E1F22"));
    private static readonly SolidColorBrush DarkSelection = new(Color.Parse("#573574F0"));
    private static readonly SolidColorBrush LightSelection = new(Color.Parse("#383574F0"));

    public TerminalSurfaceView()
    {
        InitializeComponent();
        AttachedToVisualTree += OnAttached;
        ActualThemeVariantChanged += OnThemeVariantChanged;
        AddHandler(KeyDownEvent, OnTerminalTunnelKeyDown, RoutingStrategies.Tunnel);
    }

    public void FocusTerminal() =>
        Dispatcher.UIThread.Post(() => TerminalHost.Focus(), DispatcherPriority.Input);

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ApplyTerminalPalette();
        FocusTerminal();
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) =>
        ApplyTerminalPalette();

    private void ApplyTerminalPalette()
    {
        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var palette = isDark ? DarkPalette : LightPalette;

        for (var i = 0; i < palette.Length; i++)
            TerminalHost.Resources[$"SvcSystems.UI.TerminalColor{i}"] = palette[i];

        ViewportPanel.Background = palette[0];
        TerminalHost.Background = palette[0];
        TerminalHost.CaretBrush = isDark ? DarkCaret : LightCaret;
        TerminalHost.SelectionBrush = isDark ? DarkSelection : LightSelection;
        TerminalHost.InvalidateVisual();
    }

    private void OnTerminalTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TerminalSessionViewModel vm)
            return;

        // Do not intercept keys while typing inside the floating search box.
        if (SearchInput.IsFocused)
            return;

        var ctrlShift = KeyModifiers.Control | KeyModifiers.Shift;
        if (e.KeyModifiers == ctrlShift)
        {
            switch (e.Key)
            {
                case Key.C:
                    CopyAsync(clearSelection: false).ObserveBackground();
                    e.Handled = true;
                    return;

                case Key.V:
                    PasteAsync().ObserveBackground();
                    e.Handled = true;
                    return;

                case Key.F:
                    vm.OpenSearch();
                    Dispatcher.UIThread.Post(() =>
                    {
                        SearchInput.Focus();
                        SearchInput.SelectAll();
                    }, DispatcherPriority.Input);
                    e.Handled = true;
                    return;
            }
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C && vm.SmartCopy && TerminalHost.HasSelection)
        {
            CopyAsync(clearSelection: true).ObserveBackground();
            e.Handled = true;
        }
    }

    private void OnSearchInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TerminalSessionViewModel vm)
            return;

        if (e.Key == Key.Escape)
        {
            vm.CloseSearch();
            TerminalHost.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                vm.PreviousSearchMatch();
            else
                vm.NextSearchMatch();
            e.Handled = true;
        }
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e) =>
        CopyAsync(clearSelection: false).ObserveBackground();

    private void OnPasteClick(object? sender, RoutedEventArgs e) =>
        PasteAsync().ObserveBackground();

    private async Task CopyAsync(bool clearSelection)
    {
        await TerminalHost.CopySelectionAsync();
        if (clearSelection)
            TerminalHost.Model?.ClearSelection();
        TerminalHost.Focus();
    }

    private async Task PasteAsync()
    {
        await TerminalHost.PasteFromClipboardAsync();
        TerminalHost.Focus();
    }

    private void OnSelectAllClick(object? sender, RoutedEventArgs e)
    {
        TerminalHost.SelectAll();
        TerminalHost.Focus();
    }
}
