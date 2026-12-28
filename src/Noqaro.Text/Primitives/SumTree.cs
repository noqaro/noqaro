using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Noqaro.Text;

public readonly record struct SeekHit<TItem, TSummary>(
    TSummary PrefixSummary,
    TItem Item,
    int IndexInLeaf)
    where TSummary : struct, IMonoid<TSummary>;

public readonly record struct SeekOutOfBounds<TSummary>(TSummary TotalSummary)
    where TSummary : struct, IMonoid<TSummary>;

public union SeekResult<TItem, TSummary>(
    SeekHit<TItem, TSummary>,
    SeekOutOfBounds<TSummary>) : IEquatable<SeekResult<TItem, TSummary>>
    where TSummary : struct, IMonoid<TSummary>
{
    public bool Equals(SeekResult<TItem, TSummary> other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is SeekResult<TItem, TSummary> other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(SeekResult<TItem, TSummary> left, SeekResult<TItem, TSummary> right) => left.Equals(right);
    public static bool operator !=(SeekResult<TItem, TSummary> left, SeekResult<TItem, TSummary> right) => !left.Equals(right);
}

public readonly record struct PositionedItem<TItem, TSummary>(
    TSummary PrefixSummary,
    TItem Item)
    where TSummary : struct, IMonoid<TSummary>;

public readonly record struct ItemSplitLeft<TItem>(TItem Left);
public readonly record struct ItemSplitRight<TItem>(TItem Right);
public readonly record struct ItemSplitBoth<TItem>(TItem Left, TItem Right);

public union ItemSplit<TItem>(
    ItemSplitLeft<TItem>,
    ItemSplitRight<TItem>,
    ItemSplitBoth<TItem>) : IEquatable<ItemSplit<TItem>>
{
    public static ItemSplit<TItem> LeftOnly(TItem left) => new ItemSplitLeft<TItem>(left);
    public static ItemSplit<TItem> RightOnly(TItem right) => new ItemSplitRight<TItem>(right);
    public static ItemSplit<TItem> Both(TItem left, TItem right) => new ItemSplitBoth<TItem>(left, right);

    public bool Equals(ItemSplit<TItem> other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is ItemSplit<TItem> other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(ItemSplit<TItem> left, ItemSplit<TItem> right) => left.Equals(right);
    public static bool operator !=(ItemSplit<TItem> left, ItemSplit<TItem> right) => !left.Equals(right);
}

/// <summary>
/// Immutable summarized B+Tree sequence indexed by monoid dimensions.
/// </summary>
public sealed class SumTree<TItem, TSummary>
    where TItem : ISummarizable<TSummary>, ICoalescable<TItem>
    where TSummary : struct, IMonoid<TSummary>
{
    internal const int MaxChildren = 16;
    internal const int MinChildren = MaxChildren / 2;
    internal const int MaxStackDepth = 16;

    public static SumTree<TItem, TSummary> Empty { get; } = new(null);

    internal Node? Root { get; }

    private SumTree(Node? root)
    {
        Root = root;
    }

    public bool IsEmpty => Root is null;
    public bool HasSameRoot(SumTree<TItem, TSummary> other) => ReferenceEquals(Root, other.Root);
    public TSummary Summary => Root is null ? TSummary.Identity : Root.TotalSummary;
    internal int Height => Root?.Height ?? 0;

    public static SumTree<TItem, TSummary> FromItem(TItem item)
    {
        ReadOnlySpan<TItem> single = new(ref item);
        return new SumTree<TItem, TSummary>(new LeafNode(single));
    }

    public static SumTree<TItem, TSummary> FromItems(ReadOnlySpan<TItem> items)
    {
        if (items.IsEmpty)
            return Empty;

        var compacted = new List<TItem>(items.Length) { items[0] };
        for (int i = 1; i < items.Length; i++)
        {
            TItem prev = compacted[^1];
            TItem curr = items[i];
            if (TItem.TryMerge(in prev, in curr, out TItem merged))
                compacted[^1] = merged;
            else
                compacted.Add(curr);
        }

        ReadOnlySpan<TItem> span = CollectionsMarshal.AsSpan(compacted);
        if (span.Length <= MaxChildren)
            return new SumTree<TItem, TSummary>(new LeafNode(span));

        List<Node> level = BuildLeaves(span);
        while (level.Count > 1)
            level = BuildInternalLevel(CollectionsMarshal.AsSpan(level));

        return new SumTree<TItem, TSummary>(level[0]);
    }

    public static SumTree<TItem, TSummary> Concat(
        SumTree<TItem, TSummary> left,
        SumTree<TItem, TSummary> right)
    {
        if (left.Root is null)
            return right;
        if (right.Root is null)
            return left;

        return new SumTree<TItem, TSummary>(ConcatNodes(left.Root, right.Root));
    }

    public SumTree<TItem, TSummary> Append(TItem item) =>
        Concat(this, FromItem(item));

    public SeekResult<TItem, TSummary> Seek<TDim, TMeasure>(TMeasure target, Affinity affinity)
        where TDim : IDimension<TSummary, TMeasure>
        where TMeasure : struct, IMonoid<TMeasure>, IComparable<TMeasure>
    {
        if (TrySeek<TDim, TMeasure>(target, affinity, out TSummary prefix, out TItem item, out int index))
            return new SeekHit<TItem, TSummary>(prefix, item, index);

        return new SeekOutOfBounds<TSummary>(Summary);
    }

    public bool TrySeek<TDim, TMeasure>(
        TMeasure target,
        Affinity affinity,
        out TSummary prefixSummary,
        out TItem item,
        out int indexInLeaf)
        where TDim : IDimension<TSummary, TMeasure>
        where TMeasure : struct, IMonoid<TMeasure>, IComparable<TMeasure>
    {
        if (Root is null)
        {
            prefixSummary = TSummary.Identity;
            item = default!;
            indexInLeaf = -1;
            return false;
        }

        TSummary prefix = TSummary.Identity;
        Node current = Root;

        while (current is InternalNode inner)
        {
            ReadOnlySpan<Node> children = inner.Children;
            ReadOnlySpan<TSummary> childPrefixes = inner.PrefixSummaries;
            int chosen = -1;

            for (int i = 0; i < children.Length; i++)
            {
                TSummary candidate = TSummary.Combine(in prefix, in childPrefixes[i]);
                int cmp = TDim.Project(in candidate).CompareTo(target);
                if (affinity == Affinity.Backward ? cmp >= 0 : cmp > 0)
                {
                    chosen = i;
                    if (i > 0)
                        prefix = TSummary.Combine(in prefix, in childPrefixes[i - 1]);
                    break;
                }
            }

            if (chosen < 0)
            {
                prefixSummary = Root.TotalSummary;
                item = default!;
                indexInLeaf = -1;
                return false;
            }

            current = children[chosen];
        }

        var leaf = (LeafNode)current;
        ReadOnlySpan<TItem> items = leaf.Items;
        ReadOnlySpan<TSummary> leafPrefixes = leaf.PrefixSummaries;

        for (int i = 0; i < items.Length; i++)
        {
            TSummary candidate = TSummary.Combine(in prefix, in leafPrefixes[i]);
            int cmp = TDim.Project(in candidate).CompareTo(target);
            if (affinity == Affinity.Backward ? cmp >= 0 : cmp > 0)
            {
                if (i > 0)
                    prefix = TSummary.Combine(in prefix, in leafPrefixes[i - 1]);
                prefixSummary = prefix;
                item = items[i];
                indexInLeaf = i;
                return true;
            }
        }

        prefixSummary = Root.TotalSummary;
        item = default!;
        indexInLeaf = -1;
        return false;
    }

    public bool TrySeekClamped<TDim, TMeasure>(
        TMeasure target,
        Affinity affinity,
        out TSummary prefixSummary,
        out TItem item)
        where TDim : IDimension<TSummary, TMeasure>
        where TMeasure : struct, IMonoid<TMeasure>, IComparable<TMeasure>
    {
        if (Root is null)
        {
            prefixSummary = TSummary.Identity;
            item = default!;
            return false;
        }

        if (TrySeek<TDim, TMeasure>(target, affinity, out prefixSummary, out item, out _))
            return true;

        SeekRightmostLeaf(Root, out prefixSummary, out item);
        return true;
    }

    private static void SeekRightmostLeaf(Node root, out TSummary prefix, out TItem item)
    {
        prefix = TSummary.Identity;
        Node current = root;
        while (current is InternalNode inner)
        {
            ReadOnlySpan<Node> children = inner.Children;
            int last = children.Length - 1;
            if (last > 0)
            {
                TSummary prior = inner.PrefixSummaries[last - 1];
                prefix = TSummary.Combine(in prefix, in prior);
            }
            current = children[last];
        }

        var leaf = (LeafNode)current;
        ReadOnlySpan<TItem> items = leaf.Items;
        int lastItem = items.Length - 1;
        if (lastItem > 0)
        {
            TSummary prior = leaf.PrefixSummaries[lastItem - 1];
            prefix = TSummary.Combine(in prefix, in prior);
        }

        item = items[lastItem];
    }

    public (SumTree<TItem, TSummary> Left, SumTree<TItem, TSummary> Right) Split<TDim, TMeasure>(
        TMeasure target,
        Affinity affinity,
        Func<TItem, TSummary, ItemSplit<TItem>> splitItem)
        where TDim : IDimension<TSummary, TMeasure>
        where TMeasure : struct, IMonoid<TMeasure>, IComparable<TMeasure>
    {
        if (Root is null)
            return (Empty, Empty);

        if (target.CompareTo(TMeasure.Identity) <= 0 && affinity == Affinity.Backward)
            return (Empty, this);

        TSummary rootTotal = Root.TotalSummary;
        int endCmp = target.CompareTo(TDim.Project(in rootTotal));
        if (endCmp > 0 || (endCmp == 0 && affinity == Affinity.Forward))
            return (this, Empty);

        TSummary prefix = TSummary.Identity;
        var (leftNode, rightNode) = SplitNode<TDim, TMeasure>(Root, ref prefix, target, affinity, splitItem);
        return (new SumTree<TItem, TSummary>(leftNode), new SumTree<TItem, TSummary>(rightNode));
    }

    public ItemEnumerator GetEnumerator() => new(Root);

    public PositionedEnumerator EnumerateFrom<TDim, TMeasure>(TMeasure target, Affinity affinity)
        where TDim : IDimension<TSummary, TMeasure>
        where TMeasure : struct, IMonoid<TMeasure>, IComparable<TMeasure>
        => PositionedEnumerator.Create<TDim, TMeasure>(Root, target, affinity);

    internal void VerifyInvariants()
    {
        if (Root is not null)
            VerifyNode(Root, isRoot: true);
    }

    private static void VerifyNode(Node node, bool isRoot)
    {
        switch (node)
        {
            case LeafNode leaf:
                ReadOnlySpan<TItem> items = leaf.Items;
                if (!isRoot && (items.Length < MinChildren || items.Length > MaxChildren))
                    throw new InvalidOperationException($"Leaf count {items.Length} violates [{MinChildren}, {MaxChildren}].");
                if (items.Length == 0 || items.Length > MaxChildren)
                    throw new InvalidOperationException($"Root leaf count {items.Length} invalid.");

                TSummary acc = TSummary.Identity;
                for (int i = 0; i < items.Length; i++)
                {
                    TSummary s = items[i].Summary;
                    acc = TSummary.Combine(in acc, in s);
                }

                if (!EqualityComparer<TSummary>.Default.Equals(acc, leaf.TotalSummary))
                    throw new InvalidOperationException("Leaf summary mismatch.");
                break;

            case InternalNode inner:
                ReadOnlySpan<Node> children = inner.Children;
                if (!isRoot && (children.Length < MinChildren || children.Length > MaxChildren))
                    throw new InvalidOperationException($"Internal child count {children.Length} violates [{MinChildren}, {MaxChildren}].");
                if (children.Length < 2 || children.Length > MaxChildren)
                    throw new InvalidOperationException($"Root internal child count {children.Length} invalid.");

                TSummary innerAcc = TSummary.Identity;
                for (int i = 0; i < children.Length; i++)
                {
                    Node child = children[i];
                    if (child.Height != inner.Height - 1)
                        throw new InvalidOperationException($"Non-uniform B+Tree height: expected {inner.Height - 1}, got {child.Height}.");

                    VerifyNode(child, isRoot: false);
                    TSummary cs = child.TotalSummary;
                    innerAcc = TSummary.Combine(in innerAcc, in cs);
                }

                if (!EqualityComparer<TSummary>.Default.Equals(innerAcc, inner.TotalSummary))
                    throw new InvalidOperationException("Internal summary mismatch.");
                break;
        }
    }

    private static (Node? Left, Node? Right) SplitNode<TDim, TMeasure>(
        Node node,
        ref TSummary prefix,
        TMeasure target,
        Affinity affinity,
        Func<TItem, TSummary, ItemSplit<TItem>> splitItem)
        where TDim : IDimension<TSummary, TMeasure>
        where TMeasure : struct, IMonoid<TMeasure>, IComparable<TMeasure>
    {
        if (node is LeafNode leaf)
        {
            ReadOnlySpan<TItem> items = leaf.Items;
            ReadOnlySpan<TSummary> leafPrefixes = leaf.PrefixSummaries;

            for (int i = 0; i < items.Length; i++)
            {
                TSummary candidate = TSummary.Combine(in prefix, in leafPrefixes[i]);
                int cmp = TDim.Project(in candidate).CompareTo(target);

                if (affinity == Affinity.Backward ? cmp >= 0 : cmp > 0)
                {
                    TSummary beforeItem = i > 0 ? TSummary.Combine(in prefix, in leafPrefixes[i - 1]) : prefix;
                    ItemSplit<TItem> parts = splitItem(items[i], beforeItem);

                    ItemInlineBuffer2x leftBuf = default;
                    int leftCount = 0;
                    for (int j = 0; j < i; j++)
                        leftBuf[leftCount++] = items[j];

                    ItemInlineBuffer2x rightBuf = default;
                    int rightCount = 0;

                    switch (parts.Value)
                    {
                        case ItemSplitLeft<TItem>(var l):
                            AppendCoalesced(ref leftBuf, ref leftCount, l);
                            break;
                        case ItemSplitRight<TItem>(var r):
                            rightBuf[rightCount++] = r;
                            break;
                        case ItemSplitBoth<TItem>(var l, var r):
                            AppendCoalesced(ref leftBuf, ref leftCount, l);
                            rightBuf[rightCount++] = r;
                            break;
                    }

                    for (int j = i + 1; j < items.Length; j++)
                        AppendCoalesced(ref rightBuf, ref rightCount, items[j]);

                    Node? leftResult = leftCount == 0
                        ? null
                        : BuildSmallLeafOrPair(MemoryMarshal.CreateReadOnlySpan(ref leftBuf[0], leftCount));
                    Node? rightResult = rightCount == 0
                        ? null
                        : BuildSmallLeafOrPair(MemoryMarshal.CreateReadOnlySpan(ref rightBuf[0], rightCount));
                    return (leftResult, rightResult);
                }
            }

            prefix = TSummary.Combine(in prefix, in leaf.TotalSummary);
            return (leaf, null);
        }

        var inner = (InternalNode)node;
        ReadOnlySpan<Node> children = inner.Children;
        ReadOnlySpan<TSummary> childPrefixes = inner.PrefixSummaries;

        for (int i = 0; i < children.Length; i++)
        {
            TSummary candidate = TSummary.Combine(in prefix, in childPrefixes[i]);
            int cmp = TDim.Project(in candidate).CompareTo(target);

            if (affinity == Affinity.Backward ? cmp >= 0 : cmp > 0)
            {
                if (i > 0)
                    prefix = TSummary.Combine(in prefix, in childPrefixes[i - 1]);

                var (midLeft, midRight) = SplitNode<TDim, TMeasure>(
                    children[i],
                    ref prefix,
                    target,
                    affinity,
                    splitItem);

                Node? leftAcc = null;
                for (int j = 0; j < i; j++)
                    leftAcc = leftAcc is null ? children[j] : ConcatNodes(leftAcc, children[j]);
                if (midLeft is not null)
                    leftAcc = leftAcc is null ? midLeft : ConcatNodes(leftAcc, midLeft);

                Node? rightAcc = midRight;
                for (int j = i + 1; j < children.Length; j++)
                    rightAcc = rightAcc is null ? children[j] : ConcatNodes(rightAcc, children[j]);

                return (leftAcc, rightAcc);
            }
        }

        prefix = TSummary.Combine(in prefix, in inner.TotalSummary);
        return (inner, null);
    }

    private static void AppendCoalesced(ref ItemInlineBuffer2x buf, ref int count, TItem item)
    {
        if (count > 0)
        {
            TItem prev = buf[count - 1];
            if (TItem.TryMerge(in prev, in item, out TItem merged))
            {
                buf[count - 1] = merged;
                return;
            }
        }
        buf[count++] = item;
    }

    private static Node BuildSmallLeafOrPair(ReadOnlySpan<TItem> items)
    {
        if (items.Length <= MaxChildren)
            return new LeafNode(items);

        int mid = items.Length / 2;
        ChildInlineBuffer2x pair = default;
        pair[0] = new LeafNode(items[..mid]);
        pair[1] = new LeafNode(items[mid..]);
        return new InternalNode(MemoryMarshal.CreateReadOnlySpan(ref pair[0], 2));
    }

    private static Node ConcatNodes(Node left, Node right)
    {
        if (left.Height == right.Height)
        {
            if (left is LeafNode leftLeaf && right is LeafNode rightLeaf)
                return MergeTwoLeaves(leftLeaf, rightLeaf);

            return MergeTwoInternals((InternalNode)left, (InternalNode)right);
        }

        if (left.Height > right.Height)
        {
            var leftInner = (InternalNode)left;
            ReadOnlySpan<Node> children = leftInner.Children;
            int lastIdx = children.Length - 1;
            Node mergedTail = ConcatNodes(children[lastIdx], right);

            if (mergedTail.Height == leftInner.Height - 1)
                return ReplaceLastChild(leftInner, mergedTail);

            var splitTail = (InternalNode)mergedTail;
            Debug.Assert(splitTail.Count == 2);
            return ReplaceLastChildWithTwo(leftInner, splitTail.Children[0], splitTail.Children[1]);
        }
        else
        {
            var rightInner = (InternalNode)right;
            Node mergedHead = ConcatNodes(left, rightInner.Children[0]);

            if (mergedHead.Height == rightInner.Height - 1)
                return ReplaceFirstChild(rightInner, mergedHead);

            var splitHead = (InternalNode)mergedHead;
            Debug.Assert(splitHead.Count == 2);
            return ReplaceFirstChildWithTwo(rightInner, splitHead.Children[0], splitHead.Children[1]);
        }
    }

    private static Node MergeTwoLeaves(LeafNode left, LeafNode right)
    {
        ItemInlineBuffer2x combined = default;
        int count = 0;

        ReadOnlySpan<TItem> lItems = left.Items;
        for (int i = 0; i < lItems.Length; i++)
            combined[count++] = lItems[i];

        ReadOnlySpan<TItem> rItems = right.Items;
        for (int i = 0; i < rItems.Length; i++)
            AppendCoalesced(ref combined, ref count, rItems[i]);

        return BuildSmallLeafOrPair(MemoryMarshal.CreateReadOnlySpan(ref combined[0], count));
    }

    private static Node MergeTwoInternals(InternalNode left, InternalNode right)
    {
        ChildInlineBuffer2x all = default;
        ReadOnlySpan<Node> lc = left.Children;
        ReadOnlySpan<Node> rc = right.Children;
        int total = lc.Length + rc.Length;

        lc.CopyTo(MemoryMarshal.CreateSpan(ref all[0], lc.Length));
        rc.CopyTo(MemoryMarshal.CreateSpan(ref all[lc.Length], rc.Length));
        return FinalizeInternalChildren(MemoryMarshal.CreateReadOnlySpan(ref all[0], total));
    }

    private static Node ReplaceLastChild(InternalNode parent, Node replacement)
    {
        ReadOnlySpan<Node> pc = parent.Children;
        int n = pc.Length;
        ChildInlineBuffer2x buf = default;
        int count = 0;

        if (Underflowed(replacement))
        {
            for (int i = 0; i < n - 2; i++)
                buf[count++] = pc[i];

            AppendRebalancedPair(ref buf, ref count, pc[n - 2], replacement);
            return FinalizeInternalChildren(MemoryMarshal.CreateReadOnlySpan(ref buf[0], count));
        }

        for (int i = 0; i < n - 1; i++)
            buf[count++] = pc[i];
        buf[count++] = replacement;
        return new InternalNode(MemoryMarshal.CreateReadOnlySpan(ref buf[0], count));
    }

    private static Node ReplaceFirstChild(InternalNode parent, Node replacement)
    {
        ReadOnlySpan<Node> pc = parent.Children;
        int n = pc.Length;
        ChildInlineBuffer2x buf = default;
        int count = 0;

        if (Underflowed(replacement))
        {
            AppendRebalancedPair(ref buf, ref count, replacement, pc[1]);
            for (int i = 2; i < n; i++)
                buf[count++] = pc[i];

            return FinalizeInternalChildren(MemoryMarshal.CreateReadOnlySpan(ref buf[0], count));
        }

        buf[count++] = replacement;
        for (int i = 1; i < n; i++)
            buf[count++] = pc[i];
        return new InternalNode(MemoryMarshal.CreateReadOnlySpan(ref buf[0], count));
    }

    private static Node ReplaceLastChildWithTwo(InternalNode parent, Node first, Node second)
    {
        ReadOnlySpan<Node> pc = parent.Children;
        int n = pc.Length;
        ChildInlineBuffer2x buf = default;
        int count = 0;
        for (int i = 0; i < n - 1; i++)
            buf[count++] = pc[i];
        buf[count++] = first;
        buf[count++] = second;
        return FinalizeInternalChildren(MemoryMarshal.CreateReadOnlySpan(ref buf[0], count));
    }

    private static Node ReplaceFirstChildWithTwo(InternalNode parent, Node first, Node second)
    {
        ReadOnlySpan<Node> pc = parent.Children;
        int n = pc.Length;
        ChildInlineBuffer2x buf = default;
        int count = 0;
        buf[count++] = first;
        buf[count++] = second;
        for (int i = 1; i < n; i++)
            buf[count++] = pc[i];
        return FinalizeInternalChildren(MemoryMarshal.CreateReadOnlySpan(ref buf[0], count));
    }

    private static bool Underflowed(Node node) => node switch
    {
        LeafNode l => l.Count < MinChildren,
        InternalNode i => i.Count < MinChildren,
        _ => false
    };

    private static void AppendRebalancedPair(ref ChildInlineBuffer2x target, ref int count, Node a, Node b)
    {
        if (a is LeafNode la && b is LeafNode lb)
        {
            Node merged = MergeTwoLeaves(la, lb);
            if (merged is LeafNode singleLeaf)
            {
                target[count++] = singleLeaf;
            }
            else
            {
                var pair = (InternalNode)merged;
                target[count++] = pair.Children[0];
                target[count++] = pair.Children[1];
            }
            return;
        }

        var ia = (InternalNode)a;
        var ib = (InternalNode)b;
        ChildInlineBuffer2x grand = default;
        ReadOnlySpan<Node> ac = ia.Children;
        ReadOnlySpan<Node> bc = ib.Children;
        int total = ac.Length + bc.Length;
        ac.CopyTo(MemoryMarshal.CreateSpan(ref grand[0], ac.Length));
        bc.CopyTo(MemoryMarshal.CreateSpan(ref grand[ac.Length], bc.Length));
        ReadOnlySpan<Node> grandSpan = MemoryMarshal.CreateReadOnlySpan(ref grand[0], total);

        if (total <= MaxChildren)
        {
            target[count++] = new InternalNode(grandSpan);
        }
        else
        {
            int mid = total / 2;
            target[count++] = new InternalNode(grandSpan[..mid]);
            target[count++] = new InternalNode(grandSpan[mid..]);
        }
    }

    private static Node FinalizeInternalChildren(ReadOnlySpan<Node> children)
    {
        if (children.Length == 1)
            return children[0];

        if (children.Length <= MaxChildren)
            return new InternalNode(children);

        int mid = children.Length / 2;
        ChildInlineBuffer2x pair = default;
        pair[0] = new InternalNode(children[..mid]);
        pair[1] = new InternalNode(children[mid..]);
        return new InternalNode(MemoryMarshal.CreateReadOnlySpan(ref pair[0], 2));
    }

    private static List<Node> BuildLeaves(ReadOnlySpan<TItem> items)
    {
        int total = items.Length;
        var leaves = new List<Node>((total + MaxChildren - 1) / MaxChildren);
        int index = 0;

        while (total - index > MaxChildren + MinChildren)
        {
            leaves.Add(new LeafNode(items.Slice(index, MaxChildren)));
            index += MaxChildren;
        }

        int remaining = total - index;
        if (remaining <= MaxChildren)
        {
            leaves.Add(new LeafNode(items.Slice(index, remaining)));
        }
        else
        {
            int firstHalf = remaining / 2;
            leaves.Add(new LeafNode(items.Slice(index, firstHalf)));
            leaves.Add(new LeafNode(items[(index + firstHalf)..]));
        }

        return leaves;
    }

    private static List<Node> BuildInternalLevel(ReadOnlySpan<Node> nodes)
    {
        int total = nodes.Length;
        if (total <= MaxChildren)
            return [new InternalNode(nodes)];

        var parents = new List<Node>((total + MaxChildren - 1) / MaxChildren);
        int index = 0;

        while (total - index > MaxChildren + MinChildren)
        {
            parents.Add(new InternalNode(nodes.Slice(index, MaxChildren)));
            index += MaxChildren;
        }

        int remaining = total - index;
        if (remaining <= MaxChildren)
        {
            parents.Add(new InternalNode(nodes.Slice(index, remaining)));
        }
        else
        {
            int firstHalf = remaining / 2;
            parents.Add(new InternalNode(nodes.Slice(index, firstHalf)));
            parents.Add(new InternalNode(nodes[(index + firstHalf)..]));
        }

        return parents;
    }

    [InlineArray(MaxChildren)]
    internal struct ItemInlineBuffer
    {
        private TItem _element0;
    }

    [InlineArray(MaxChildren * 2)]
    private struct ItemInlineBuffer2x
    {
        private TItem _element0;
    }

    [InlineArray(MaxChildren)]
    internal struct ChildInlineBuffer
    {
        private Node _element0;
    }

    [InlineArray(MaxChildren * 2)]
    private struct ChildInlineBuffer2x
    {
        private Node _element0;
    }

    [InlineArray(MaxChildren)]
    internal struct SummaryInlineBuffer
    {
        private TSummary _element0;
    }

    internal readonly record struct CursorFrame(InternalNode Node, int NextChild);

    [InlineArray(MaxStackDepth)]
    internal struct CursorFrameBuffer
    {
        private CursorFrame _element0;
    }

    internal abstract class Node
    {
        public int Height { get; }
        public int Count { get; }
        public TSummary TotalSummary;

        protected Node(int height, int count)
        {
            Height = height;
            Count = count;
            TotalSummary = TSummary.Identity;
        }
    }

    internal sealed class LeafNode : Node
    {
        private ItemInlineBuffer _items;
        private SummaryInlineBuffer _prefixes;

        public LeafNode(ReadOnlySpan<TItem> items)
            : base(0, items.Length)
        {
            Debug.Assert(items.Length is > 0 and <= MaxChildren);
            TSummary acc = TSummary.Identity;
            for (int i = 0; i < items.Length; i++)
            {
                _items[i] = items[i];
                TSummary s = items[i].Summary;
                acc = TSummary.Combine(in acc, in s);
                _prefixes[i] = acc;
            }
            TotalSummary = acc;
        }

        public ReadOnlySpan<TItem> Items => MemoryMarshal.CreateReadOnlySpan(ref _items[0], Count);
        public ReadOnlySpan<TSummary> PrefixSummaries => MemoryMarshal.CreateReadOnlySpan(ref _prefixes[0], Count);
    }

    internal sealed class InternalNode : Node
    {
        private ChildInlineBuffer _children;
        private SummaryInlineBuffer _prefixes;

        public InternalNode(ReadOnlySpan<Node> children)
            : base(children[0].Height + 1, children.Length)
        {
            Debug.Assert(children.Length is >= 2 and <= MaxChildren);
            TSummary acc = TSummary.Identity;
            for (int i = 0; i < children.Length; i++)
            {
                _children[i] = children[i];
                acc = TSummary.Combine(in acc, in children[i].TotalSummary);
                _prefixes[i] = acc;
            }
            TotalSummary = acc;
        }

        public ReadOnlySpan<Node> Children => MemoryMarshal.CreateReadOnlySpan(ref _children[0], Count);
        public ReadOnlySpan<TSummary> PrefixSummaries => MemoryMarshal.CreateReadOnlySpan(ref _prefixes[0], Count);
    }

    public struct ItemEnumerator
    {
        private CursorFrameBuffer _stack;
        private int _stackCount;
        private LeafNode? _currentLeaf;
        private int _itemIndex;
        private TItem _current;

        internal ItemEnumerator(Node? root)
        {
            _stack = default;
            _stackCount = 0;
            _currentLeaf = null;
            _itemIndex = -1;
            _current = default!;

            if (root is null)
                return;

            Node cursor = root;
            while (cursor is InternalNode inner)
            {
                if (inner.Count > 1)
                    _stack[_stackCount++] = new CursorFrame(inner, 1);
                cursor = inner.Children[0];
            }

            _currentLeaf = (LeafNode)cursor;
        }

        public readonly TItem Current => _current;

        public bool MoveNext()
        {
            if (_currentLeaf is null)
                return false;

            _itemIndex++;
            if (_itemIndex < _currentLeaf.Count)
            {
                _current = _currentLeaf.Items[_itemIndex];
                return true;
            }

            while (_stackCount > 0)
            {
                CursorFrame top = _stack[--_stackCount];
                ReadOnlySpan<Node> children = top.Node.Children;
                if (top.NextChild < children.Length)
                {
                    if (top.NextChild + 1 < children.Length)
                        _stack[_stackCount++] = new CursorFrame(top.Node, top.NextChild + 1);

                    Node cursor = children[top.NextChild];
                    while (cursor is InternalNode childInner)
                    {
                        if (childInner.Count > 1)
                            _stack[_stackCount++] = new CursorFrame(childInner, 1);
                        cursor = childInner.Children[0];
                    }

                    _currentLeaf = (LeafNode)cursor;
                    _itemIndex = 0;
                    _current = _currentLeaf.Items[0];
                    return true;
                }
            }

            _currentLeaf = null;
            return false;
        }
    }

    public struct PositionedEnumerator
    {
        private CursorFrameBuffer _stack;
        private int _stackCount;
        private LeafNode? _currentLeaf;
        private int _nextIndex;
        private TSummary _nextPrefix;
        private PositionedItem<TItem, TSummary> _current;

        internal static PositionedEnumerator Create<TDim, TMeasure>(
            Node? root,
            TMeasure target,
            Affinity affinity)
            where TDim : IDimension<TSummary, TMeasure>
            where TMeasure : struct, IMonoid<TMeasure>, IComparable<TMeasure>
        {
            var enumerator = new PositionedEnumerator
            {
                _nextPrefix = TSummary.Identity,
                _current = default
            };

            if (root is null)
                return enumerator;

            TSummary prefix = TSummary.Identity;
            Node cursor = root;

            while (cursor is InternalNode inner)
            {
                ReadOnlySpan<Node> children = inner.Children;
                ReadOnlySpan<TSummary> childPrefixes = inner.PrefixSummaries;
                int chosen = -1;

                for (int i = 0; i < children.Length; i++)
                {
                    TSummary candidate = TSummary.Combine(in prefix, in childPrefixes[i]);
                    int cmp = TDim.Project(in candidate).CompareTo(target);
                    if (affinity == Affinity.Backward ? cmp >= 0 : cmp > 0)
                    {
                        chosen = i;
                        if (i > 0)
                            prefix = TSummary.Combine(in prefix, in childPrefixes[i - 1]);
                        break;
                    }
                }

                if (chosen < 0)
                    return enumerator;

                if (chosen + 1 < children.Length)
                    enumerator._stack[enumerator._stackCount++] = new CursorFrame(inner, chosen + 1);

                cursor = children[chosen];
            }

            var leaf = (LeafNode)cursor;
            ReadOnlySpan<TItem> items = leaf.Items;
            ReadOnlySpan<TSummary> leafPrefixes = leaf.PrefixSummaries;

            for (int i = 0; i < items.Length; i++)
            {
                TSummary candidate = TSummary.Combine(in prefix, in leafPrefixes[i]);
                int cmp = TDim.Project(in candidate).CompareTo(target);
                if (affinity == Affinity.Backward ? cmp >= 0 : cmp > 0)
                {
                    if (i > 0)
                        prefix = TSummary.Combine(in prefix, in leafPrefixes[i - 1]);

                    enumerator._currentLeaf = leaf;
                    enumerator._nextIndex = i;
                    enumerator._nextPrefix = prefix;
                    return enumerator;
                }
            }

            return enumerator;
        }

        public readonly PositionedItem<TItem, TSummary> Current => _current;
        public readonly PositionedEnumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            if (_currentLeaf is null)
                return false;

            if (_nextIndex >= _currentLeaf.Count)
            {
                if (!AdvanceToNextLeaf())
                {
                    _currentLeaf = null;
                    return false;
                }
            }

            TItem item = _currentLeaf.Items[_nextIndex++];
            _current = new PositionedItem<TItem, TSummary>(_nextPrefix, item);
            TSummary itemSummary = item.Summary;
            _nextPrefix = TSummary.Combine(in _nextPrefix, in itemSummary);
            return true;
        }

        private bool AdvanceToNextLeaf()
        {
            while (_stackCount > 0)
            {
                CursorFrame top = _stack[--_stackCount];
                ReadOnlySpan<Node> children = top.Node.Children;
                if (top.NextChild < children.Length)
                {
                    if (top.NextChild + 1 < children.Length)
                        _stack[_stackCount++] = new CursorFrame(top.Node, top.NextChild + 1);

                    Node cursor = children[top.NextChild];
                    while (cursor is InternalNode childInner)
                    {
                        if (childInner.Count > 1)
                            _stack[_stackCount++] = new CursorFrame(childInner, 1);
                        cursor = childInner.Children[0];
                    }

                    _currentLeaf = (LeafNode)cursor;
                    _nextIndex = 0;
                    return true;
                }
            }

            return false;
        }
    }

    internal delegate bool SubtreePruneVisitor<TState>(ref TState state, in TSummary prefixSummary, in TSummary subtreeSummary);
    internal delegate void LeafItemVisitor<TState>(ref TState state, in TSummary prefixSummary, TItem item);

    internal void TraversePruned<TState>(
        ref TState state,
        SubtreePruneVisitor<TState> tryPrune,
        LeafItemVisitor<TState> visitItem)
    {
        if (Root is null)
            return;

        TSummary prefix = TSummary.Identity;
        TraverseNodePruned(Root, ref prefix, ref state, tryPrune, visitItem);
    }

    private static void TraverseNodePruned<TState>(
        Node node,
        ref TSummary prefix,
        ref TState state,
        SubtreePruneVisitor<TState> tryPrune,
        LeafItemVisitor<TState> visitItem)
    {
        if (tryPrune(ref state, in prefix, in node.TotalSummary))
        {
            prefix = TSummary.Combine(in prefix, in node.TotalSummary);
            return;
        }

        if (node is InternalNode inner)
        {
            ReadOnlySpan<Node> children = inner.Children;
            for (int i = 0; i < children.Length; i++)
                TraverseNodePruned(children[i], ref prefix, ref state, tryPrune, visitItem);
            return;
        }

        var leaf = (LeafNode)node;
        ReadOnlySpan<TItem> items = leaf.Items;
        for (int i = 0; i < items.Length; i++)
        {
            TSummary itemSummary = items[i].Summary;
            if (!tryPrune(ref state, in prefix, in itemSummary))
                visitItem(ref state, in prefix, items[i]);
            prefix = TSummary.Combine(in prefix, in itemSummary);
        }
    }
}
