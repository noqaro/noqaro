using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Noqaro.Jewel.Assists;

public sealed class SearchBoxAssist
{
    public static readonly AttachedProperty<FlyoutBase?> HistoryFlyoutProperty =
        AvaloniaProperty.RegisterAttached<SearchBoxAssist, TextBox, FlyoutBase?>("HistoryFlyout");

    static SearchBoxAssist()
    {
        HistoryFlyoutProperty.Changed.AddClassHandler<TextBox>(OnHistoryFlyoutChanged);
    }

    private SearchBoxAssist()
    {
    }

    public static FlyoutBase? GetHistoryFlyout(TextBox element) => element.GetValue(HistoryFlyoutProperty);

    public static void SetHistoryFlyout(TextBox element, FlyoutBase? value) => element.SetValue(HistoryFlyoutProperty, value);

    private static void OnHistoryFlyoutChanged(TextBox textBox, AvaloniaPropertyChangedEventArgs e)
    {
        textBox.RemoveHandler(InputElement.KeyDownEvent, OnTextBoxKeyDown);
        if (e.NewValue is FlyoutBase)
        {
            textBox.AddHandler(InputElement.KeyDownEvent, OnTextBoxKeyDown, RoutingStrategies.Tunnel);
        }
    }

    private static void OnTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || sender is not TextBox textBox || !textBox.IsEnabled)
        {
            return;
        }

        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt)
        {
            var flyout = GetHistoryFlyout(textBox);
            if (flyout is not null)
            {
                flyout.ShowAt(textBox);
                e.Handled = true;
            }
        }
    }
}
