using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.Display;

public sealed record EmptyHit
{
    public static EmptyHit Instance { get; } = new();
}

public sealed record TextHit(
    ByteOffset Offset,
    Affinity Affinity,
    int DisplayRow,
    int VisualColumn);

public sealed record InlayHintHit(InlayHint Hint);
public sealed record CodeLensHit(CodeLens Lens);
public sealed record FoldBadgeHit(int DocumentLine, ByteOffset Offset);

/// <summary>
/// Hit-test result across editor regions and inline elements.
/// </summary>
public union EditorHitResult(
    EmptyHit,
    TextHit,
    InlayHintHit,
    CodeLensHit,
    FoldBadgeHit) : IEquatable<EditorHitResult>
{
    public static EditorHitResult Empty => EmptyHit.Instance;
    public bool Equals(EditorHitResult other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is EditorHitResult other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(EditorHitResult left, EditorHitResult right) => left.Equals(right);
    public static bool operator !=(EditorHitResult left, EditorHitResult right) => !left.Equals(right);
}

internal readonly record struct CodeLensHitBounds(Rect Bounds, CodeLens Lens);

internal sealed record ViewportFrame(
    EditorSessionState State,
    ImmutableArray<PeerPresence> Peers,
    EditorViewOptions Options,
    EditorPalette Palette,
    DisplayMap Map,
    double LineHeight,
    double CharAdvanceWidth,
    Typeface Typeface,
    double FontSize,
    Size ViewportSize,
    Size ScrollExtent,
    Vector ScrollOffset,
    int FirstVisibleRowIndex,
    ImmutableArray<FormattedVisualRow> VisibleRows)
{
    public int LastVisibleRowIndex => FirstVisibleRowIndex + VisibleRows.Length - 1;

    public bool TryGetVisibleRow(int rowIndex, out FormattedVisualRow formatted)
    {
        int local = rowIndex - FirstVisibleRowIndex;
        if ((uint)local < (uint)VisibleRows.Length)
        {
            formatted = VisibleRows[local];
            return true;
        }

        formatted = null!;
        return false;
    }
}
