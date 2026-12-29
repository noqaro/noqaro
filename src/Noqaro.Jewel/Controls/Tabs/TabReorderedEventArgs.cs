using Avalonia.Interactivity;

namespace Noqaro.Jewel.Controls;

/// <summary>Event arguments raised after a tab item is reordered within an <see cref="AdvancedTabStrip"/>.</summary>
public sealed class TabReorderedEventArgs(
    RoutedEvent routedEvent,
    object? source,
    object? item,
    int oldIndex,
    int newIndex)
    : RoutedEventArgs(routedEvent, source)
{
    public object? Item { get; } = item;

    public int OldIndex { get; } = oldIndex;

    public int NewIndex { get; } = newIndex;
}
