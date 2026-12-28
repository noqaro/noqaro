using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Shared close, pointer, keyboard, and pseudo-class behavior for closable tab controls and items.
/// </summary>
internal static class ClosableTabBehavior
{
    public static bool RequestClose(
        Control item,
        bool isClosable,
        bool isPinned,
        RoutedEvent<TabClosingEventArgs> closingEvent,
        RoutedEvent<RoutedEventArgs> closedEvent,
        ICommand? closeCommand,
        object? closeCommandParameter)
    {
        if (!isClosable || isPinned)
            return false;

        var closingArgs = new TabClosingEventArgs(closingEvent, item);
        item.RaiseEvent(closingArgs);
        if (closingArgs.Cancel)
            return false;

        var param = closeCommandParameter ?? item.DataContext ?? item;
        if (closeCommand is { } cmd && cmd.CanExecute(param))
            cmd.Execute(param);

        item.RaiseEvent(new RoutedEventArgs(closedEvent, item));
        return true;
    }

    public static Button? RebindCloseButton(
        Button? previous,
        TemplateAppliedEventArgs e,
        EventHandler<RoutedEventArgs> handler)
    {
        if (previous is not null)
            previous.Click -= handler;

        var next = e.NameScope.Find<Button>("PART_CloseButton");
        if (next is not null)
            next.Click += handler;

        return next;
    }

    public static void HandleMiddleClick(PointerReleasedEventArgs e, bool isClosable, bool isPinned, Func<bool> requestClose)
    {
        if (!e.Handled && e.InitialPressMouseButton == MouseButton.Middle && isClosable && !isPinned)
        {
            e.Handled = true;
            requestClose();
        }
    }

    public static void SyncPseudoClasses(
        IPseudoClasses classes,
        bool isClosable,
        bool isPinned,
        bool isDirty,
        bool isActive,
        TabVariant variant)
    {
        classes.Set(":closable", isClosable && !isPinned);
        classes.Set(":pinned", isPinned);
        classes.Set(":dirty", isDirty);
        classes.Set(":editor", variant == TabVariant.Editor);
        classes.Set(":active", isActive);
    }

    public static bool HandleKeyDown<TContainer>(
        SelectingItemsControl owner,
        KeyEventArgs e,
        Func<TContainer, bool> requestClose)
        where TContainer : Control
    {
        if (e.Handled || owner.ItemCount == 0 || e.Source is not Control source)
            return false;

        var container = source.FindAncestorOfType<TContainer>(includeSelf: true);
        if (container is null)
            return false;

        var index = owner.IndexFromContainer(container);
        if (index < 0)
            return false;

        var count = owner.ItemCount;
        int? targetIndex = e.Key switch
        {
            Key.Left => (index - 1 + count) % count,
            Key.Right => (index + 1) % count,
            Key.Home => 0,
            Key.End => count - 1,
            _ => null
        };

        if (targetIndex is { } nextIndex)
        {
            owner.SelectedIndex = nextIndex;
            if (owner.ContainerFromIndex(nextIndex) is Control target)
                target.Focus();
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Delete)
        {
            requestClose(container);
            e.Handled = true;
            return true;
        }

        return false;
    }
}
