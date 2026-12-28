using System.Collections;
using System.Collections.Specialized;

namespace Noqaro.Jewel.Controls.Utils;

internal class TreeDataGridItemsSourceView : INotifyCollectionChanged, ICollectionChangedListener, IDisposable
{
    public static TreeDataGridItemsSourceView Empty { get; } = new(Array.Empty<object>());

    private IList? _inner;
    private NotifyCollectionChangedEventHandler? _collectionChanged;

    public TreeDataGridItemsSourceView(IEnumerable source)
    {
        ArgumentNullException.ThrowIfNull(source);

        _inner = source switch
        {
            TreeDataGridItemsSourceView => throw new ArgumentException("Cannot wrap an existing ItemsSourceView.", nameof(source)),
            IList list => list,
            INotifyCollectionChanged => throw new ArgumentException(
                "Collection implements INotifyCollectionChanged but not IList.",
                nameof(source)),
            IEnumerable<object> iObj => new List<object>(iObj),
            _ => new List<object>(source.Cast<object>())
        };
    }

    public int Count => Inner.Count;

    public IList Inner
    {
        get
        {
            if (_inner is null)
                ThrowDisposed();
            return _inner!;
        }
    }

    public object? this[int index] => GetAt(index);

    public event NotifyCollectionChangedEventHandler? CollectionChanged
    {
        add
        {
            if (_inner is null)
                ThrowDisposed();

            if (_collectionChanged is null && _inner is INotifyCollectionChanged incc)
                CollectionChangedEventManager.Instance.AddListener(incc, this);

            _collectionChanged += value;
        }
        remove
        {
            if (_inner is null)
                ThrowDisposed();

            _collectionChanged -= value;

            if (_collectionChanged is null && _inner is INotifyCollectionChanged incc)
                CollectionChangedEventManager.Instance.RemoveListener(incc, this);
        }
    }

    public void Dispose()
    {
        if (_collectionChanged is not null && _inner is INotifyCollectionChanged incc)
            CollectionChangedEventManager.Instance.RemoveListener(incc, this);

        _collectionChanged = null;
        _inner = null;
        GC.SuppressFinalize(this);
    }

    public object? GetAt(int index) => Inner[index];

    public int IndexOf(object? item) => Inner.IndexOf(item);

    public static TreeDataGridItemsSourceView GetOrCreate(IEnumerable? items)
    {
        return items switch
        {
            TreeDataGridItemsSourceView isv => isv,
            null => Empty,
            _ => new TreeDataGridItemsSourceView(items),
        };
    }

    void ICollectionChangedListener.PreChanged(INotifyCollectionChanged sender, NotifyCollectionChangedEventArgs e)
    {
    }

    void ICollectionChangedListener.Changed(INotifyCollectionChanged sender, NotifyCollectionChangedEventArgs e)
    {
        OnItemsSourceChanged(e);
    }

    void ICollectionChangedListener.PostChanged(INotifyCollectionChanged sender, NotifyCollectionChangedEventArgs e)
    {
    }

    internal void AddListener(ICollectionChangedListener listener)
    {
        if (Inner is INotifyCollectionChanged incc)
            CollectionChangedEventManager.Instance.AddListener(incc, listener);
    }

    internal void RemoveListener(ICollectionChangedListener listener)
    {
        if (Inner is INotifyCollectionChanged incc)
            CollectionChangedEventManager.Instance.RemoveListener(incc, listener);
    }

    protected void OnItemsSourceChanged(NotifyCollectionChangedEventArgs args)
    {
        _collectionChanged?.Invoke(this, args);
    }

    private static void ThrowDisposed() => throw new ObjectDisposedException(nameof(TreeDataGridItemsSourceView));
}

internal class TreeDataGridItemsSourceView<T> : TreeDataGridItemsSourceView, IReadOnlyList<T>
{
    public new static TreeDataGridItemsSourceView<T> Empty { get; } = new(Array.Empty<T>());

    public TreeDataGridItemsSourceView(IEnumerable<T> source)
        : base(source)
    {
    }

    private TreeDataGridItemsSourceView(IEnumerable source)
        : base(source)
    {
    }

    public new T this[int index] => GetAt(index)!;

    public new T? GetAt(int index) => (T?)Inner[index];

    public IEnumerator<T> GetEnumerator() => Inner.Cast<T>().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => Inner.GetEnumerator();

    public static new TreeDataGridItemsSourceView<T> GetOrCreate(IEnumerable? items)
    {
        return items switch
        {
            TreeDataGridItemsSourceView<T> isv => isv,
            null => Empty,
            _ => new TreeDataGridItemsSourceView<T>(items),
        };
    }
}
