using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Noqaro.Controls.Editor.Display;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Pinned scope header displaying enclosing declarations at the top of the viewport.
/// </summary>
public sealed class EditorStickyHeader : Control
{
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private EditorSurface? _surface;
    private EditorGutter? _gutter;
    private ImmutableArray<int> _pinnedLines = [];
    private Pen? _bottomBorderPen;
    private IBrush? _cachedBorderBrush;

    public ImmutableArray<int> PinnedDocumentLines => _pinnedLines;

    public EditorStickyHeader()
    {
        ClipToBounds = true;
        Cursor = HandCursor;
    }

    internal void Bind(EditorSurface? surface, EditorGutter? gutter)
    {
        if (!ReferenceEquals(_surface, surface))
        {
            if (_surface is not null)
                _surface.FrameChanged -= OnSurfaceFrameChanged;
            _surface = surface;
            if (_surface is not null)
                _surface.FrameChanged += OnSurfaceFrameChanged;
        }

        _gutter = gutter;
        RecomputePinnedLines();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_surface is null || _pinnedLines.IsEmpty)
            return new Size(0, 0);

        double w = double.IsInfinity(availableSize.Width) ? 0.0 : availableSize.Width;
        return new Size(w, (_pinnedLines.Length * _surface.LineHeight) + 1.0);
    }

    public override void Render(DrawingContext context)
    {
        if (_surface is null || _pinnedLines.IsEmpty || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        ViewportFrame? frame = _surface.CurrentFrame;
        EditorPalette palette = _surface.Palette;
        EditorSessionState state = _surface.Session.Current;
        double lineHeight = _surface.LineHeight;
        double gutterWidth = _gutter?.Bounds.Width ?? 0.0;
        double scrollX = frame?.ScrollOffset.X ?? 0.0;

        context.FillRectangle(palette.StickyHeaderBackground, new Rect(Bounds.Size));

        for (int i = 0; i < _pinnedLines.Length; i++)
        {
            int docLine = _pinnedLines[i];
            if ((uint)docLine >= (uint)state.Text.LineCount)
                continue;

            double rowTop = i * lineHeight;

            if (_surface.Options.ShowLineNumbers && gutterWidth > 12.0)
            {
                var lineNum = new FormattedText(
                    (docLine + 1).ToString(CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    _surface.Typeface,
                    _surface.FontSize,
                    palette.GutterForeground);
                double numRight = gutterWidth - (_surface.StateHasFolds() ? 22.0 : 10.0);
                double numX = Math.Max(4.0, numRight - lineNum.WidthIncludingTrailingWhitespace);
                context.DrawText(lineNum, new Point(numX, rowTop + ((lineHeight - lineNum.Height) * 0.5)));
            }

            using (context.PushClip(new Rect(gutterWidth, rowTop, Math.Max(0, Bounds.Width - gutterWidth), lineHeight)))
            {
                var rowDesc = new DisplayRowDescriptor(
                    RowIndex: docLine,
                    DocumentLine: docLine,
                    SubRowIndex: 0,
                    HangingIndentColumns: 0,
                    HasWrappedContinuation: false,
                    VisibleByteSpan: state.Text.GetLineSpan(docLine),
                    CollapsedPlaceholder: string.Empty,
                    TopY: rowTop,
                    TextTopY: rowTop,
                    BottomY: rowTop + lineHeight);

                FormattedVisualRow formatted = _surface.FormatArbitraryRow(rowDesc);
                double textX = gutterWidth + EditorRenderer.TextHorizontalPadding - scrollX;
                double textY = rowTop + ((lineHeight - formatted.TextLine.Height) * 0.5);
                formatted.TextLine.Draw(context, new Point(textX, textY));
            }
        }

        if (gutterWidth > 0)
        {
            var sepPen = new Pen(palette.GutterBorder, 1.0);
            context.DrawLine(sepPen, new Point(gutterWidth - 0.5, 0), new Point(gutterWidth - 0.5, Bounds.Height));
        }

        if (_bottomBorderPen is null || !ReferenceEquals(_cachedBorderBrush, palette.StickyHeaderBorder))
        {
            _cachedBorderBrush = palette.StickyHeaderBorder;
            _bottomBorderPen = new Pen(_cachedBorderBrush, 1.0);
        }

        double bottomY = Bounds.Height - 0.5;
        context.DrawLine(_bottomBorderPen, new Point(0, bottomY), new Point(Bounds.Width, bottomY));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_surface is null || _pinnedLines.IsEmpty)
            return;

        Point pt = e.GetPosition(this);
        int idx = Math.Clamp((int)Math.Floor(pt.Y / Math.Max(1.0, _surface.LineHeight)), 0, _pinnedLines.Length - 1);
        int targetLine = _pinnedLines[idx];

        ByteOffset lineStart = _surface.Session.Current.Text.GetLineSpan(targetLine).Start;
        _surface.Session.Execute(new SetSelections(SelectionSet.Caret(lineStart)), _surface.DisplayNavigator);
        _surface.ScrollToLine(targetLine, centerInViewport: false);
        _surface.Focus();
        e.Handled = true;
    }

    private void OnSurfaceFrameChanged() => RecomputePinnedLines();

    private void RecomputePinnedLines()
    {
        ImmutableArray<int> next = ComputePinnedLines();
        if (next.AsSpan().SequenceEqual(_pinnedLines.AsSpan()))
        {
            InvalidateVisual();
            return;
        }

        bool countChanged = next.Length != _pinnedLines.Length;
        _pinnedLines = next;
        IsVisible = !_pinnedLines.IsEmpty;
        if (countChanged)
            InvalidateMeasure();
        InvalidateVisual();
    }

    private ImmutableArray<int> ComputePinnedLines()
    {
        if (_surface?.CurrentFrame is not { } frame ||
            !frame.Options.EnableStickyScroll ||
            frame.Options.MaxStickyScrollLines <= 0 ||
            frame.ScrollOffset.Y <= DisplayMap.TopPadding + 1.0 ||
            frame.VisibleRows.IsEmpty)
        {
            return [];
        }

        EditorSessionState state = frame.State;
        Rope text = state.Text;
        int maxLines = frame.Options.MaxStickyScrollLines;
        int probeRow = frame.Map.FindRowAtY(frame.ScrollOffset.Y + (maxLines * frame.LineHeight * 0.5));
        int topDocLine = frame.Map.GetRow(probeRow).DocumentLine;
        if (topDocLine <= 0 || topDocLine >= text.LineCount)
            return [];

        var candidates = new List<int>(maxLines);

        if (!state.Document.FoldRegions.IsEmpty)
        {
            ByteOffset probeByte = text.GetLineSpan(topDocLine).Start;
            var enclosing = new List<(int StartLine, int EndLine)>(8);

            foreach (var (span, _) in state.Document.FoldRegions.QueryOverlapping(new Interval<ByteOffset>(probeByte, probeByte + 1)))
            {
                int sLine = text.ToPosition(span.Start).Line;
                int eLine = text.ToPosition(span.End).Line;
                if (sLine < topDocLine && eLine > topDocLine && !frame.Map.CollapsedHeaderLines.Contains(sLine))
                    enclosing.Add((sLine, eLine));
            }

            enclosing.Sort(static (a, b) => a.StartLine.CompareTo(b.StartLine));
            int lastAdded = -1;
            foreach (var (sLine, _) in enclosing)
            {
                if (sLine != lastAdded)
                {
                    candidates.Add(sLine);
                    lastAdded = sLine;
                }
            }
        }
        else
        {
            int tabSize = Math.Max(1, state.Options.TabSize);
            if (BracketAnalyzer.TryMeasureNonBlankIndent(text, topDocLine, tabSize, out int currentIndent) && currentIndent > 0)
            {
                int threshold = currentIndent;
                for (int line = topDocLine - 1, scanned = 0; line >= 0 && scanned < 250 && threshold > 0; line--, scanned++)
                {
                    if (BracketAnalyzer.TryMeasureNonBlankIndent(text, line, tabSize, out int ind) && ind < threshold)
                    {
                        candidates.Add(line);
                        threshold = ind;
                    }
                }
                candidates.Reverse();
            }
        }

        if (candidates.Count == 0)
            return [];

        if (candidates.Count > maxLines)
            return [.. candidates.Skip(candidates.Count - maxLines)];

        return [.. candidates];
    }
}

internal static class StickySurfaceExtensions
{
    public static bool StateHasFolds(this EditorSurface surface) =>
        !surface.Session.Current.Document.FoldRegions.IsEmpty;
}
