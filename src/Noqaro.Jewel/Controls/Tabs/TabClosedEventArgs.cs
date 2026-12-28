using Avalonia.Interactivity;

namespace Noqaro.Jewel.Controls;

/// <summary>Event arguments raised after a closable tab item is closed.</summary>
public sealed class TabClosedEventArgs(RoutedEvent routedEvent, object? source, object? item)
    : RoutedEventArgs(routedEvent, source)
{
    public object? Item { get; } = item;
}
