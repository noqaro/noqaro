using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Noqaro.Kernel;

public sealed class RingBuffer<T>
{
    private readonly T[] _buffer;
    private int _head;
    private int _count;

    public RingBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(capacity, 0);
        _buffer = new T[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count => _count;

    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
                throw new ArgumentOutOfRangeException(nameof(index));

            return _buffer[(_head + index) % _buffer.Length];
        }
    }

    public bool Add(T item, [MaybeNullWhen(false)] out T evicted)
    {
        if (_count < _buffer.Length)
        {
            _buffer[(_head + _count) % _buffer.Length] = item;
            _count++;
            evicted = default;
            return false;
        }

        evicted = _buffer[_head];
        _buffer[_head] = item;
        _head = (_head + 1) % _buffer.Length;
        return true;
    }

    public void Add(T item) => Add(item, out _);

    public void Clear()
    {
        Array.Clear(_buffer);
        _head = 0;
        _count = 0;
    }

    public ImmutableArray<T> ToImmutableArray()
    {
        if (_count == 0)
            return [];

        var builder = ImmutableArray.CreateBuilder<T>(_count);
        for (var i = 0; i < _count; i++)
            builder.Add(_buffer[(_head + i) % _buffer.Length]);
        return builder.MoveToImmutable();
    }
}
