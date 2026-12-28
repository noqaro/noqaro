using Avalonia.Interactivity;

namespace Noqaro.Jewel.Controls;

/// <summary>Cancelable event arguments raised before a closable tab item is closed.</summary>
public sealed class TabClosingEventArgs(RoutedEvent? routedEvent, object? source, object? item = null)
    : RoutedEventArgs(routedEvent, source)
{
    public object? Item { get; } = item ?? source;

    public bool Cancel { get; set; }
}
