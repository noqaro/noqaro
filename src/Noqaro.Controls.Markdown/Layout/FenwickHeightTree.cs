namespace Noqaro.Controls.Markdown.Layout;

internal sealed class FenwickHeightTree
{
    private double[] _values = [];
    private double[] _tree = [];
    private int _count;

    public int Count => _count;

    public double TotalHeight => _count == 0 ? 0 : QueryPrefix(_count);

    public void Reset(int count, double defaultHeight)
    {
        if (count <= 0)
        {
            _count = 0;
            return;
        }

        _count = count;
        if (_values.Length < count)
        {
            int cap = Math.Max(count, 16);
            _values = new double[cap];
            _tree = new double[cap + 1];
        }

        Array.Clear(_tree, 0, count + 1);
        for (int i = 0; i < count; i++)
        {
            _values[i] = defaultHeight;
            AddInternal(i + 1, defaultHeight);
        }
    }

    public double GetHeight(int index) =>
        (uint)index < (uint)_count ? _values[index] : 0;

    public void SetHeight(int index, double height)
    {
        if ((uint)index >= (uint)_count)
            return;

        double delta = height - _values[index];
        if (Math.Abs(delta) < 0.001)
            return;

        _values[index] = height;
        AddInternal(index + 1, delta);
    }

    public double GetOffset(int index)
    {
        if (index <= 0)
            return 0;
        if (index >= _count)
            return TotalHeight;
        return QueryPrefix(index);
    }

    public int FindIndexAtOffset(double y)
    {
        if (_count == 0 || y <= 0)
            return 0;

        int pos = 0;
        double sum = 0;
        int bit = 1;
        while ((bit << 1) <= _count)
            bit <<= 1;

        while (bit > 0)
        {
            int next = pos + bit;
            if (next <= _count && sum + _tree[next] <= y)
            {
                pos = next;
                sum += _tree[next];
            }
            bit >>= 1;
        }

        return Math.Min(pos, _count - 1);
    }

    private void AddInternal(int oneBasedIndex, double delta)
    {
        for (int i = oneBasedIndex; i <= _count; i += i & -i)
            _tree[i] += delta;
    }

    private double QueryPrefix(int count)
    {
        double sum = 0;
        for (int i = count; i > 0; i -= i & -i)
            sum += _tree[i];
        return sum;
    }
}
