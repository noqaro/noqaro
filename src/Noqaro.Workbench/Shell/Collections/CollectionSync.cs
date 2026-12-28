using System.Collections.ObjectModel;
using Avalonia.Collections;

namespace Noqaro.Workbench.Shell.Collections;

internal static class CollectionSync
{
    public static void Reconcile<T>(
        IList<T> target,
        IReadOnlyList<T> desired,
        IEqualityComparer<T>? comparer = null,
        Action<T>? onBeforeInsert = null)
    {
        comparer ??= EqualityComparer<T>.Default;

        if (target.Count == desired.Count && IsEqualSequence(target, desired, comparer))
            return;

        var desiredSet = new HashSet<T>(desired, comparer);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(target[i]))
                target.RemoveAt(i);
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            if (i < target.Count && comparer.Equals(target[i], item))
                continue;

            var existingIndex = IndexOf(target, item, comparer);
            if (existingIndex >= 0)
            {
                MoveItem(target, existingIndex, i);
            }
            else
            {
                onBeforeInsert?.Invoke(item);
                target.Insert(i, item);
            }
        }

        while (target.Count > desired.Count)
            target.RemoveAt(target.Count - 1);
    }

    private static bool IsEqualSequence<T>(IList<T> target, IReadOnlyList<T> desired, IEqualityComparer<T> comparer)
    {
        for (var i = 0; i < desired.Count; i++)
        {
            if (!comparer.Equals(target[i], desired[i]))
                return false;
        }
        return true;
    }

    private static int IndexOf<T>(IList<T> target, T item, IEqualityComparer<T> comparer)
    {
        for (var i = 0; i < target.Count; i++)
        {
            if (comparer.Equals(target[i], item))
                return i;
        }
        return -1;
    }

    private static void MoveItem<T>(IList<T> target, int oldIndex, int newIndex)
    {
        switch (target)
        {
            case ObservableCollection<T> observable:
                observable.Move(oldIndex, newIndex);
                break;
            case AvaloniaList<T> avaloniaList:
                avaloniaList.Move(oldIndex, newIndex);
                break;
            default:
                var item = target[oldIndex];
                target.RemoveAt(oldIndex);
                target.Insert(newIndex, item);
                break;
        }
    }
}
