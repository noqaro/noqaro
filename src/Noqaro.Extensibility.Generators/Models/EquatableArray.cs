using System.Collections;
using System.Collections.Immutable;

namespace Noqaro.Extensibility.Generators.Models;

internal readonly struct EquatableArray<T>(ImmutableArray<T> items) : IEquatable<EquatableArray<T>>, IEnumerable<T>
    where T : IEquatable<T>
{
    public static EquatableArray<T> Empty => new(ImmutableArray<T>.Empty);

    public ImmutableArray<T> Items { get; } = items.IsDefault ? ImmutableArray<T>.Empty : items;
    public int Length => Items.Length;
    public bool IsEmpty => Items.IsDefaultOrEmpty;
    public T this[int index] => Items[index];

    public bool Equals(EquatableArray<T> other)
    {
        if (Length != other.Length)
            return false;

        for (var i = 0; i < Length; i++)
        {
            if (!Items[i].Equals(other.Items[i]))
                return false;
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;
            foreach (var item in Items)
                hash = hash * 31 + item.GetHashCode();
            return hash;
        }
    }

    public ImmutableArray<T>.Enumerator GetEnumerator() => Items.GetEnumerator();
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => ((IEnumerable<T>)Items).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)Items).GetEnumerator();

    public static implicit operator EquatableArray<T>(ImmutableArray<T> items) => new(items);
}
