using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.TreeSitter;

internal sealed class TsTreeHandle : SafeHandle
{
    public TsTreeHandle(IntPtr ownedPtr)
        : base(IntPtr.Zero, ownsHandle: true)
    {
        SetHandle(ownedPtr);
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        TreeSitterNative.ts_tree_delete(handle);
        return true;
    }
}

public readonly record struct SyntaxNodeInfo(
    string Type,
    Interval<ByteOffset> Span,
    bool IsNamed);

/// <summary>
/// Thread-safe immutable handle to a parsed syntax tree paired with its <see cref="Rope"/> snapshot.
/// </summary>
public sealed class SyntaxTreeSnapshot : IDisposable
{
    private readonly TsTreeHandle _handle;

    public Rope Text { get; }
    public DocumentSnapshot? Basis { get; }
    public string LanguageId { get; }

    internal SyntaxTreeSnapshot(IntPtr treePtr, Rope text, string languageId, DocumentSnapshot? basis)
    {
        _handle = new TsTreeHandle(treePtr);
        Text = text;
        LanguageId = languageId;
        Basis = basis;
    }

    public bool IsDisposed => _handle.IsClosed || _handle.IsInvalid;

    public bool HasSyntaxErrors
    {
        get
        {
            if (!TryAcquireHandle(out IntPtr ptr))
                return false;

            try
            {
                TSNode root = TreeSitterNative.ts_tree_root_node(ptr);
                return !TreeSitterNative.ts_node_is_null(root) && TreeSitterNative.ts_node_has_error(root);
            }
            finally
            {
                _handle.DangerousRelease();
            }
        }
    }

    public string RootNodeType
    {
        get
        {
            if (!TryAcquireHandle(out IntPtr ptr))
                return string.Empty;

            try
            {
                TSNode root = TreeSitterNative.ts_tree_root_node(ptr);
                return GetNodeTypeName(root);
            }
            finally
            {
                _handle.DangerousRelease();
            }
        }
    }

    internal IntPtr CloneNativeTreeHandle()
    {
        if (!TryAcquireHandle(out IntPtr ptr))
            return IntPtr.Zero;

        try
        {
            return TreeSitterNative.ts_tree_copy(ptr);
        }
        finally
        {
            _handle.DangerousRelease();
        }
    }

    /// <summary>
    /// Returns enclosing named syntax nodes from innermost to outermost covering <paramref name="span"/>.
    /// </summary>
    public ImmutableArray<SyntaxNodeInfo> GetNamedAncestorChain(Interval<ByteOffset> span)
    {
        if (!TryAcquireHandle(out IntPtr ptr))
            return [];

        try
        {
            TSNode root = TreeSitterNative.ts_tree_root_node(ptr);
            if (TreeSitterNative.ts_node_is_null(root))
                return [];

            uint start = (uint)Math.Clamp(span.Start.Value, 0, Text.ByteLength.Value);
            uint end = (uint)Math.Clamp(span.End.Value, (int)start, Text.ByteLength.Value);

            TSNode cursor = TreeSitterNative.ts_node_named_descendant_for_byte_range(root, start, end);
            var chain = ImmutableArray.CreateBuilder<SyntaxNodeInfo>();

            while (!TreeSitterNative.ts_node_is_null(cursor))
            {
                Interval<ByteOffset> nodeSpan = GetNodeByteInterval(cursor, Text);
                if (!nodeSpan.IsEmpty && (chain.Count == 0 || chain[^1].Span != nodeSpan))
                {
                    chain.Add(new SyntaxNodeInfo(
                        GetNodeTypeName(cursor),
                        nodeSpan,
                        TreeSitterNative.ts_node_is_named(cursor)));
                }

                cursor = TreeSitterNative.ts_node_parent(cursor);
            }

            return chain.ToImmutable();
        }
        finally
        {
            _handle.DangerousRelease();
        }
    }

    /// <summary>
    /// Finds the smallest enclosing named AST node strictly larger than <paramref name="currentSpan"/>.
    /// </summary>
    public bool TryFindEnclosingExpansion(Interval<ByteOffset> currentSpan, out SyntaxNodeInfo expansion)
    {
        ImmutableArray<SyntaxNodeInfo> chain = GetNamedAncestorChain(currentSpan);
        foreach (SyntaxNodeInfo info in chain)
        {
            if (info.Span.Start <= currentSpan.Start &&
                info.Span.End >= currentSpan.End &&
                info.Span != currentSpan)
            {
                expansion = info;
                return true;
            }
        }

        expansion = default;
        return false;
    }

    /// <summary>
    /// Returns the innermost syntax node (named or punctuation) covering <paramref name="offset"/>.
    /// </summary>
    public bool TryGetSmallestNodeAt(ByteOffset offset, out SyntaxNodeInfo nodeInfo)
    {
        nodeInfo = default;
        if (!TryAcquireHandle(out IntPtr ptr))
            return false;

        try
        {
            TSNode root = TreeSitterNative.ts_tree_root_node(ptr);
            if (TreeSitterNative.ts_node_is_null(root))
                return false;

            uint b = (uint)Math.Clamp(offset.Value, 0, Math.Max(0, Text.ByteLength.Value - 1));
            TSNode node = TreeSitterNative.ts_node_descendant_for_byte_range(root, b, b);
            if (TreeSitterNative.ts_node_is_null(node))
                return false;

            nodeInfo = new SyntaxNodeInfo(
                GetNodeTypeName(node),
                GetNodeByteInterval(node, Text),
                TreeSitterNative.ts_node_is_named(node));
            return true;
        }
        finally
        {
            _handle.DangerousRelease();
        }
    }

    public void Dispose() => _handle.Dispose();

    private bool TryAcquireHandle(out IntPtr ptr)
    {
        ptr = IntPtr.Zero;
        if (_handle.IsClosed || _handle.IsInvalid)
            return false;

        bool added = false;
        try
        {
            _handle.DangerousAddRef(ref added);
            if (!added)
                return false;

            ptr = _handle.DangerousGetHandle();
            if (ptr == IntPtr.Zero)
            {
                _handle.DangerousRelease();
                return false;
            }

            return true;
        }
        catch (ObjectDisposedException)
        {
            if (added)
                _handle.DangerousRelease();
            return false;
        }
    }

    internal static Interval<ByteOffset> GetNodeByteInterval(TSNode node, Rope text)
    {
        ByteOffset s = text.SnapToScalarBoundary(new ByteOffset((int)TreeSitterNative.ts_node_start_byte(node)), Affinity.Backward);
        ByteOffset e = text.SnapToScalarBoundary(new ByteOffset((int)TreeSitterNative.ts_node_end_byte(node)), Affinity.Backward);
        return s <= e ? new Interval<ByteOffset>(s, e) : Interval<ByteOffset>.EmptyAt(s);
    }

    internal static string GetNodeTypeName(TSNode node)
    {
        IntPtr ptr = TreeSitterNative.ts_node_type(node);
        return ptr == IntPtr.Zero ? string.Empty : (Marshal.PtrToStringUTF8(ptr) ?? string.Empty);
    }
}
