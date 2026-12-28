using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.Display;

internal enum InlinePillKind : byte
{
    Inlay,
    FoldBadge,
    GhostText,
    Preedit
}

internal readonly record struct InlinePillInfo(
    InlinePillKind Kind,
    int TextSourceIndex,
    int TextSourceLength,
    int RelativeAnchorByte,
    Affinity Affinity,
    string RawText,
    string Tag);

internal enum SegmentKind : byte
{
    DocumentText,
    TabStop,
    VirtualBeforeCaret,
    VirtualAfterCaret
}

internal readonly record struct SourceSegment(
    int SourceStart,
    int SourceLength,
    int CharStartInRaw,
    int RelByteStart,
    int RelByteLength,
    bool IsAsciiSlice,
    SegmentKind Kind);

internal sealed class TabStopRun : DrawableTextRun
{
    private readonly Size _size;
    private readonly double _baseline;
    private readonly TextRunProperties _properties;
    private readonly Pen? _whitespacePen;

    public TabStopRun(
        double width,
        double height,
        double baseline,
        TextRunProperties properties,
        Pen? whitespacePen)
    {
        _size = new Size(Math.Max(1.0, width), height);
        _baseline = baseline;
        _properties = properties;
        _whitespacePen = whitespacePen;
    }

    public override int Length => 1;
    public override Size Size => _size;
    // Avalonia TextLineImpl measures DrawableTextRun.Baseline in pixels from run top (not a 0..1 ratio).
    public override double Baseline => _baseline;
    public override TextRunProperties Properties => _properties;

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        if (_properties.BackgroundBrush is { } bg)
            drawingContext.FillRectangle(bg, new Rect(origin, _size));

        if (_whitespacePen is not null && _size.Width >= 4.0)
        {
            double midY = origin.Y + (_size.Height * 0.5);
            double ax1 = origin.X + 1.5;
            double ax2 = origin.X + _size.Width - 1.5;
            double head = Math.Clamp((ax2 - ax1) * 0.28, 1.5, 2.8);
            drawingContext.DrawLine(_whitespacePen, new Point(ax1, midY), new Point(ax2, midY));
            drawingContext.DrawLine(_whitespacePen, new Point(ax2 - head, midY - head), new Point(ax2, midY));
            drawingContext.DrawLine(_whitespacePen, new Point(ax2 - head, midY + head), new Point(ax2, midY));
        }
    }
}

internal sealed class InlinePillRun : DrawableTextRun
{
    private readonly FormattedText _formattedText;
    private readonly IBrush? _pillBackground;
    private readonly double _horizontalPadding;
    private readonly double _outerMargin;
    private readonly Size _size;
    private readonly double _baseline;
    private readonly TextRunProperties _properties;

    public InlinePillRun(
        string text,
        Typeface typeface,
        double fontSize,
        double lineHeight,
        double lineBaseline,
        IBrush foreground,
        IBrush? pillBackground,
        TextRunProperties hostProperties,
        double horizontalPadding = 5.0,
        double outerMargin = 2.0)
    {
        _pillBackground = pillBackground;
        _horizontalPadding = horizontalPadding;
        _outerMargin = outerMargin;
        _properties = hostProperties;
        _baseline = lineBaseline;

        _formattedText = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            foreground);

        double totalWidth = _formattedText.WidthIncludingTrailingWhitespace + ((horizontalPadding + outerMargin) * 2.0);
        _size = new Size(Math.Max(4.0, Math.Ceiling(totalWidth)), lineHeight);
    }

    public override int Length => 1;
    public override Size Size => _size;
    public override double Baseline => _baseline;
    public override TextRunProperties Properties => _properties;

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        if (_pillBackground is not null)
        {
            double pillH = Math.Max(4.0, _size.Height - 2.0);
            var pillRect = new Rect(
                origin.X + _outerMargin,
                origin.Y + ((_size.Height - pillH) * 0.5),
                Math.Max(2.0, _size.Width - (_outerMargin * 2.0)),
                pillH);
            drawingContext.FillRectangle(_pillBackground, pillRect, cornerRadius: 4.0f);
        }

        double textX = origin.X + _outerMargin + _horizontalPadding;
        double textY = origin.Y + (_baseline - _formattedText.Baseline);
        drawingContext.DrawText(_formattedText, new Point(textX, textY));
    }
}

internal sealed class FormattedVisualRow
{
    public DisplayRowDescriptor Descriptor { get; }
    public TextLine TextLine { get; }
    public string RawLineText { get; }
    public bool IsPureMonospaceAscii { get; }
    public double CharAdvanceWidth { get; }
    public ImmutableArray<InlinePillInfo> Pills { get; }
    public int PreeditCaretSourceIndex { get; }

    private readonly SourceSegment[] _segments;

    public FormattedVisualRow(
        DisplayRowDescriptor descriptor,
        TextLine textLine,
        string rawLineText,
        bool isPureMonospaceAscii,
        double charAdvanceWidth,
        SourceSegment[] segments,
        int preeditCaretSourceIndex,
        ImmutableArray<InlinePillInfo> pills)
    {
        Descriptor = descriptor;
        TextLine = textLine;
        RawLineText = rawLineText;
        IsPureMonospaceAscii = isPureMonospaceAscii;
        CharAdvanceWidth = charAdvanceWidth;
        _segments = segments;
        PreeditCaretSourceIndex = preeditCaretSourceIndex;
        Pills = pills;
    }

    public double Width => TextLine.WidthIncludingTrailingWhitespace;

    public FormattedVisualRow WithDescriptor(DisplayRowDescriptor descriptor) =>
        descriptor == Descriptor
            ? this
            : new FormattedVisualRow(
                descriptor,
                TextLine,
                RawLineText,
                IsPureMonospaceAscii,
                CharAdvanceWidth,
                _segments,
                PreeditCaretSourceIndex,
                Pills);

    public double ByteOffsetToX(ByteOffset byteOffset)
    {
        Interval<ByteOffset> span = Descriptor.VisibleByteSpan;
        int clampedByte = Math.Clamp(byteOffset.Value, span.Start.Value, span.End.Value);

        if (IsPureMonospaceAscii)
            return (clampedByte - span.Start.Value) * CharAdvanceWidth;

        int relByte = clampedByte - span.Start.Value;
        int sourceIdx = MapRelByteToSourceIndex(relByte);
        return TextLine.GetDistanceFromCharacterHit(new CharacterHit(sourceIdx));
    }

    public double PrimaryCaretToX(ByteOffset headOffset, bool hasPreeditOnRow)
    {
        if (hasPreeditOnRow && PreeditCaretSourceIndex >= 0)
            return TextLine.GetDistanceFromCharacterHit(new CharacterHit(PreeditCaretSourceIndex));

        return ByteOffsetToX(headOffset);
    }

    public ByteOffset XToByteOffset(double x, Rope fullText)
    {
        if (x <= 0.0)
            return Descriptor.VisibleByteSpan.Start;

        if (IsPureMonospaceAscii && CharAdvanceWidth > 0.0)
        {
            int col = (int)Math.Round(x / CharAdvanceWidth, MidpointRounding.AwayFromZero);
            int maxCols = Descriptor.VisibleByteSpan.End - Descriptor.VisibleByteSpan.Start;
            return Descriptor.VisibleByteSpan.Start + Math.Clamp(col, 0, maxCols);
        }

        CharacterHit hit = TextLine.GetCharacterHitFromDistance(x);
        int sourceIdx = hit.FirstCharacterIndex + hit.TrailingLength;
        int relByte = MapSourceIndexToRelByte(sourceIdx);
        return fullText.SnapToScalarBoundary(Descriptor.VisibleByteSpan.Start + relByte, Affinity.Backward);
    }

    private int MapRelByteToSourceIndex(int relByte)
    {
        if (_segments.Length == 0)
            return 0;

        for (int i = 0; i < _segments.Length; i++)
        {
            ref readonly SourceSegment seg = ref _segments[i];
            if (seg.Kind == SegmentKind.VirtualBeforeCaret)
            {
                if (relByte < seg.RelByteStart)
                    return seg.SourceStart;
                continue;
            }

            if (seg.Kind == SegmentKind.VirtualAfterCaret)
            {
                if (relByte <= seg.RelByteStart)
                    return seg.SourceStart;
                continue;
            }

            if (relByte >= seg.RelByteStart && relByte < seg.RelByteStart + seg.RelByteLength)
            {
                int byteDelta = relByte - seg.RelByteStart;
                if (byteDelta == 0)
                    return seg.SourceStart;
                if (seg.IsAsciiSlice || seg.Kind == SegmentKind.TabStop)
                    return seg.SourceStart + byteDelta;

                return seg.SourceStart + AdvanceUtf16ByUtf8Bytes(RawLineText.AsSpan(seg.CharStartInRaw, seg.SourceLength), byteDelta);
            }
        }

        ref readonly SourceSegment last = ref _segments[^1];
        if (last.Kind == SegmentKind.VirtualAfterCaret && relByte <= last.RelByteStart)
            return last.SourceStart;
        return last.SourceStart + last.SourceLength;
    }

    private int MapSourceIndexToRelByte(int sourceIdx)
    {
        if (_segments.Length == 0 || sourceIdx <= 0)
            return 0;

        for (int i = 0; i < _segments.Length; i++)
        {
            ref readonly SourceSegment seg = ref _segments[i];
            if (sourceIdx < seg.SourceStart)
                return seg.RelByteStart;

            if (sourceIdx < seg.SourceStart + seg.SourceLength)
            {
                if (seg.Kind is SegmentKind.VirtualBeforeCaret or SegmentKind.VirtualAfterCaret)
                    return seg.RelByteStart;

                int charDelta = sourceIdx - seg.SourceStart;
                if (charDelta == 0)
                    return seg.RelByteStart;
                if (seg.IsAsciiSlice || seg.Kind == SegmentKind.TabStop)
                    return seg.RelByteStart + charDelta;

                return seg.RelByteStart + Encoding.UTF8.GetByteCount(RawLineText.AsSpan(seg.CharStartInRaw, charDelta));
            }
        }

        ref readonly SourceSegment tail = ref _segments[^1];
        return tail.RelByteStart + tail.RelByteLength;
    }

    private static int AdvanceUtf16ByUtf8Bytes(ReadOnlySpan<char> chars, int targetBytes)
    {
        int accBytes = 0;
        int charPos = 0;
        while (charPos < chars.Length && accBytes < targetBytes)
        {
            char ch = chars[charPos];
            int units = char.IsHighSurrogate(ch) && charPos + 1 < chars.Length && char.IsLowSurrogate(chars[charPos + 1]) ? 2 : 1;
            int bytes = units == 2 ? 4 : (ch < 0x80 ? 1 : (ch < 0x800 ? 2 : 3));
            if (accBytes + bytes > targetBytes)
                break;
            accBytes += bytes;
            charPos += units;
        }
        return charPos;
    }
}

internal readonly record struct ShapedRowCacheKey(
    ulong ContentHash,
    ulong DecorationHash,
    int ByteLength,
    int HangingIndentColumns,
    bool ShowWhitespace);

internal sealed class LineLayoutEngine
{
    public const int MaxFormattedCharsPerLine = 2048;

    private readonly record struct RunPropsKey(
        IBrush Foreground,
        IBrush? Background,
        StyleModifiers Modifiers);

    private readonly record struct ResolvedStyle(
        IBrush Foreground,
        IBrush? Background,
        StyleModifiers Modifiers);

    private readonly record struct ByteStyleInterval(
        int LocalStart,
        int LocalEnd,
        int Priority,
        StyleClassId StyleClass,
        StyleModifiers Modifiers,
        bool IsBackgroundClass,
        bool IsTagOnly,
        int RainbowDepth);

    private static readonly TextDecorationCollection UnderlineAndStrikeDecorations =
    [
        new TextDecoration { Location = TextDecorationLocation.Underline },
        new TextDecoration { Location = TextDecorationLocation.Strikethrough }
    ];

    private readonly Dictionary<RunPropsKey, GenericTextRunProperties> _runPropsCache = new(32);
    private readonly Dictionary<IBrush, IBrush> _dimBrushCache = new(16);
    private readonly List<ByteStyleInterval> _styleIntervalScratch = new(32);
    private readonly List<int> _boundaryPointsScratch = new(64);

    public Typeface Typeface { get; private set; }
    public Typeface ItalicTypeface { get; private set; }
    public double FontSize { get; private set; }
    public double LineHeight { get; private set; }
    public double NaturalLineHeight { get; private set; }
    public double NaturalBaseline { get; private set; }
    public double CharAdvanceWidth { get; private set; }

    private GenericTextRunProperties _defaultRunProps = null!;
    private GenericTextParagraphProperties _paragraphProps = null!;
    private IBrush? _cachedWhitespaceBrush;
    private Pen? _cachedWhitespacePen;

    public LineLayoutEngine(EditorViewOptions options, EditorPalette palette)
    {
        UpdateMetrics(options, palette);
    }

    public void UpdateMetrics(EditorViewOptions options, EditorPalette palette)
    {
        Typeface = new Typeface(options.FontFamily);
        ItalicTypeface = new Typeface(options.FontFamily, FontStyle.Italic, Typeface.Weight);
        FontSize = Math.Max(8.0, options.FontSize);
        _runPropsCache.Clear();
        _dimBrushCache.Clear();
        _cachedWhitespaceBrush = null;
        _cachedWhitespacePen = null;

        _defaultRunProps = new GenericTextRunProperties(Typeface, FontSize, foregroundBrush: palette.Foreground);
        _paragraphProps = new GenericTextParagraphProperties(_defaultRunProps, textWrapping: TextWrapping.NoWrap);
        _runPropsCache[new RunPropsKey(palette.Foreground, null, StyleModifiers.None)] = _defaultRunProps;

        using TextLine? probe = TextFormatter.Current.FormatLine(
            new SingleRunTextSource("MMMMMMMMMM", _defaultRunProps),
            0,
            double.PositiveInfinity,
            _paragraphProps);

        CharAdvanceWidth = probe is not null && probe.WidthIncludingTrailingWhitespace > 0
            ? probe.WidthIncludingTrailingWhitespace / 10.0
            : FontSize * 0.6;

        NaturalLineHeight = probe?.Height ?? (FontSize * 1.3);
        NaturalBaseline = probe?.Baseline ?? (NaturalLineHeight * 0.8);
        LineHeight = Math.Max(Math.Ceiling(FontSize * options.LineHeightMultiplier), Math.Ceiling(NaturalLineHeight));
    }

    public ShapedRowCacheKey BuildRowCacheKey(
        DisplayRowDescriptor row,
        EditorSessionState state,
        bool hasGhostOnRow,
        GhostText rowGhost,
        bool showWhitespace,
        IReadOnlyDictionary<int, int>? bracketDepths)
    {
        Interval<ByteOffset> span = row.VisibleByteSpan;
        ulong contentHash = ComputeSpanContentHash(state.Text, span);
        ulong decoHash = ComputeRowDecorationHash(row, state, hasGhostOnRow, rowGhost, bracketDepths);
        return new ShapedRowCacheKey(
            contentHash,
            decoHash,
            span.End - span.Start,
            row.HangingIndentColumns,
            showWhitespace);
    }

    public FormattedVisualRow FormatRow(
        DisplayRowDescriptor row,
        EditorSessionState state,
        bool hasGhost,
        GhostText resolvedGhostText,
        EditorPalette palette,
        bool showWhitespace,
        IReadOnlyDictionary<int, int>? bracketDepths = null,
        bool includeVirtuals = true)
    {
        Rope text = state.Text;
        Interval<ByteOffset> byteSpan = row.VisibleByteSpan;
        string rawLine = DecodeLineSpan(text, byteSpan, out bool isAsciiSource);
        if (rawLine.Length > MaxFormattedCharsPerLine)
        {
            rawLine = rawLine[..MaxFormattedCharsPerLine];
            isAsciiSource = false;
        }

        SelectionRange primarySelection = state.Selections.Primary;
        ByteOffset primaryCaret = primarySelection.Head;
        bool hasCompositionHere = includeVirtuals &&
                                  state.Composition.Value is ActiveComposition { PreeditText.IsEmpty: false } &&
                                  primaryCaret >= byteSpan.Start &&
                                  primaryCaret <= byteSpan.End &&
                                  text.ToPosition(primaryCaret).Line == row.DocumentLine &&
                                  !(row.IsContinuationRow && primaryCaret == byteSpan.Start && primarySelection.HeadAffinity != Affinity.Forward) &&
                                  !(row.HasWrappedContinuation && primaryCaret == byteSpan.End && primarySelection.HeadAffinity != Affinity.Backward);

        List<InlayHint>? lineInlays = null;
        if (includeVirtuals && !state.Document.InlayHints.IsEmpty)
        {
            foreach (var (hintSpan, payload) in state.Document.InlayHints.QueryOverlapping(byteSpan))
            {
                ByteOffset offset = hintSpan.Start;
                if (string.IsNullOrEmpty(payload.Text) ||
                    offset < byteSpan.Start ||
                    offset > byteSpan.End ||
                    text.ToPosition(offset).Line != row.DocumentLine)
                {
                    continue;
                }

                if (row.IsContinuationRow && offset == byteSpan.Start && payload.Affinity == Affinity.Backward)
                    continue;
                if (row.HasWrappedContinuation && offset == byteSpan.End && payload.Affinity == Affinity.Forward)
                    continue;

                (lineInlays ??= []).Add(new InlayHint(offset, payload.Text, payload.Affinity, payload.Tag));
            }
        }

        bool hasRowGhost = includeVirtuals &&
                           hasGhost &&
                           !string.IsNullOrEmpty(resolvedGhostText.Text) &&
                           resolvedGhostText.Offset >= byteSpan.Start &&
                           resolvedGhostText.Offset <= byteSpan.End &&
                           text.ToPosition(resolvedGhostText.Offset).Line == row.DocumentLine &&
                           !(row.IsContinuationRow && resolvedGhostText.Offset == byteSpan.Start);

        bool hasTabs = rawLine.Contains('\t');
        bool hasVirtualRuns = hasCompositionHere ||
                              lineInlays is { Count: > 0 } ||
                              hasRowGhost ||
                              (includeVirtuals && row.HasCollapsedFold);
        bool canUsePureAsciiFastPath = isAsciiSource && !hasTabs && !hasVirtualRuns;

        CollectRowStyleIntervals(
            byteSpan,
            state.Document.StyleLayers,
            state.Document.DiagnosticLayers,
            state.ActiveLink,
            bracketDepths,
            _styleIntervalScratch);

        if (_styleIntervalScratch.Count == 0 && !hasTabs && !hasVirtualRuns)
        {
            SourceSegment[] plainSegments = canUsePureAsciiFastPath
                ? []
                : [new SourceSegment(0, rawLine.Length, 0, 0, byteSpan.End - byteSpan.Start, isAsciiSource, SegmentKind.DocumentText)];

            TextLine plainLine = TextFormatter.Current.FormatLine(
                new SingleRunTextSource(rawLine, _defaultRunProps),
                0,
                double.PositiveInfinity,
                _paragraphProps)!;

            return new FormattedVisualRow(
                row,
                plainLine,
                rawLine,
                canUsePureAsciiFastPath,
                CharAdvanceWidth,
                plainSegments,
                preeditCaretSourceIndex: -1,
                pills: []);
        }

        List<(int StartByte, int EndByte, ResolvedStyle Style)> styleRuns = ResolveSweepLineStyles(
            byteSpan.End - byteSpan.Start,
            _styleIntervalScratch,
            palette,
            _boundaryPointsScratch);

        if (!hasTabs && !hasVirtualRuns)
        {
            var textRuns = BuildCharacterRunsForStyledSlice(rawLine, 0, rawLine.Length, 0, styleRuns);
            if (!canUsePureAsciiFastPath && HasMixedTypefaceRuns(textRuns))
                textRuns = ResolveCompositeFallbackRuns(rawLine, textRuns);

            SourceSegment[] styledSegments = canUsePureAsciiFastPath
                ? []
                : [new SourceSegment(0, rawLine.Length, 0, 0, byteSpan.End - byteSpan.Start, isAsciiSource, SegmentKind.DocumentText)];

            TextLine styledLine = rawLine.Length == 0
                ? TextFormatter.Current.FormatLine(new SingleRunTextSource(string.Empty, _defaultRunProps), 0, double.PositiveInfinity, _paragraphProps)!
                : TextFormatter.Current.FormatLine(new NativeRunTextSource(rawLine, textRuns), 0, double.PositiveInfinity, _paragraphProps)!;

            return new FormattedVisualRow(
                row,
                styledLine,
                rawLine,
                canUsePureAsciiFastPath,
                CharAdvanceWidth,
                styledSegments,
                preeditCaretSourceIndex: -1,
                pills: []);
        }

        Pen? whitespacePen = null;
        if (showWhitespace)
        {
            if (!ReferenceEquals(_cachedWhitespaceBrush, palette.WhitespaceBrush) || _cachedWhitespacePen is null)
            {
                _cachedWhitespaceBrush = palette.WhitespaceBrush;
                _cachedWhitespacePen = new Pen(palette.WhitespaceBrush, 1.1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            }
            whitespacePen = _cachedWhitespacePen;
        }

        var nativeRuns = new List<TextRun>(16);
        var segments = new List<SourceSegment>(12);
        var pills = ImmutableArray.CreateBuilder<InlinePillInfo>();

        int tabSize = Math.Max(1, state.Options.TabSize);
        double pillFontSize = Math.Max(10.0, Math.Round(FontSize * 0.90, 1));
        int sourceIndex = 0;
        int relByte = 0;
        int inlayCursor = 0;
        bool ghostEmitted = false;
        int visualCol = row.HangingIndentColumns;
        int preeditCaretSourceIndex = -1;
        string? preeditStringHolder = null;

        void EmitPill(
            InlinePillKind kind,
            string textContent,
            int atRelByte,
            Affinity affinity,
            IBrush fg,
            IBrush? bg,
            bool italic,
            double hPad,
            double margin,
            string tag = "")
        {
            var pillRun = new InlinePillRun(
                textContent,
                italic ? ItalicTypeface : Typeface,
                kind == InlinePillKind.GhostText ? FontSize : pillFontSize,
                NaturalLineHeight,
                NaturalBaseline,
                fg,
                bg,
                _defaultRunProps,
                horizontalPadding: hPad,
                outerMargin: margin);

            SegmentKind segKind = affinity == Affinity.Forward
                ? SegmentKind.VirtualBeforeCaret
                : SegmentKind.VirtualAfterCaret;

            nativeRuns.Add(pillRun);
            segments.Add(new SourceSegment(sourceIndex, 1, 0, atRelByte, 0, IsAsciiSlice: true, segKind));
            pills.Add(new InlinePillInfo(kind, sourceIndex, 1, atRelByte, affinity, textContent, tag));
            sourceIndex += 1;
            visualCol += Math.Max(1, (int)Math.Round(pillRun.Size.Width / Math.Max(1.0, CharAdvanceWidth)));
        }

        void EmitBoundaryVirtuals(int atRelByte)
        {
            ByteOffset atByte = byteSpan.Start + atRelByte;

            if (lineInlays is not null)
            {
                for (int idx = inlayCursor; idx < lineInlays.Count && lineInlays[idx].Offset == atByte; idx++)
                {
                    InlayHint item = lineInlays[idx];
                    if (item.Affinity == Affinity.Forward)
                    {
                        EmitPill(
                            InlinePillKind.Inlay,
                            item.Text,
                            atRelByte,
                            Affinity.Forward,
                            palette.InlayForeground,
                            palette.InlayBackground,
                            italic: false,
                            hPad: 5.0,
                            margin: 2.0,
                            item.Tag);
                    }
                }
            }

            if (hasCompositionHere && primaryCaret == atByte && state.Composition.Value is ActiveComposition activeComp)
            {
                preeditStringHolder = activeComp.PreeditText.ToString();
                if (preeditStringHolder.Length > 0)
                {
                    int clampedCaretBytes = Math.Clamp(activeComp.CaretByteOffset, 0, activeComp.PreeditText.ByteLength.Value);
                    int caretChars = activeComp.PreeditText.ToUtf16Offset(new ByteOffset(clampedCaretBytes)).Value;
                    preeditCaretSourceIndex = sourceIndex + Math.Clamp(caretChars, 0, preeditStringHolder.Length);

                    nativeRuns.Add(new TextCharacters(preeditStringHolder.AsMemory(), _defaultRunProps));
                    segments.Add(new SourceSegment(sourceIndex, preeditStringHolder.Length, 0, atRelByte, 0, Ascii.IsValid(preeditStringHolder), SegmentKind.VirtualAfterCaret));
                    pills.Add(new InlinePillInfo(InlinePillKind.Preedit, sourceIndex, preeditStringHolder.Length, atRelByte, Affinity.Backward, preeditStringHolder, string.Empty));
                    sourceIndex += preeditStringHolder.Length;
                    visualCol += DisplayMap.MeasureStringDisplayColumns(preeditStringHolder.AsSpan(), visualCol, tabSize);
                }
            }

            if (lineInlays is not null)
            {
                while (inlayCursor < lineInlays.Count && lineInlays[inlayCursor].Offset == atByte)
                {
                    InlayHint item = lineInlays[inlayCursor++];
                    if (item.Affinity == Affinity.Backward)
                    {
                        EmitPill(
                            InlinePillKind.Inlay,
                            item.Text,
                            atRelByte,
                            Affinity.Backward,
                            palette.InlayForeground,
                            palette.InlayBackground,
                            italic: false,
                            hPad: 5.0,
                            margin: 2.0,
                            item.Tag);
                    }
                }
            }

            if (!ghostEmitted && hasRowGhost && resolvedGhostText.Offset == atByte)
            {
                ghostEmitted = true;
                int nl = resolvedGhostText.Text.IndexOf('\n');
                string firstLine = nl >= 0 ? resolvedGhostText.Text[..nl] : resolvedGhostText.Text;
                if (firstLine.Length > 0)
                {
                    EmitPill(
                        InlinePillKind.GhostText,
                        firstLine,
                        atRelByte,
                        Affinity.Backward,
                        palette.GhostTextForeground,
                        bg: null,
                        italic: true,
                        hPad: 0.0,
                        margin: 0.0);
                }
            }
        }

        int charPos = 0;
        while (charPos < rawLine.Length)
        {
            EmitBoundaryVirtuals(relByte);

            if (rawLine[charPos] == '\t')
            {
                int tabCols = tabSize - (visualCol % tabSize);
                ResolvedStyle tabStyle = LookupStyleAtRelByte(styleRuns, relByte, palette);
                GenericTextRunProperties tabProps = GetOrCreateRunProps(tabStyle.Foreground, tabStyle.Background, tabStyle.Modifiers);

                nativeRuns.Add(new TabStopRun(
                    tabCols * CharAdvanceWidth,
                    NaturalLineHeight,
                    NaturalBaseline,
                    tabProps,
                    whitespacePen));
                segments.Add(new SourceSegment(sourceIndex, 1, charPos, relByte, 1, IsAsciiSlice: true, SegmentKind.TabStop));

                sourceIndex += 1;
                relByte += 1;
                charPos += 1;
                visualCol += tabCols;
                continue;
            }

            int sliceStartChar = charPos;
            int sliceStartRelByte = relByte;
            bool sliceAscii = true;

            while (charPos < rawLine.Length && rawLine[charPos] != '\t')
            {
                if (charPos > sliceStartChar && HasPendingBoundaryAt( byteSpan.Start + relByte, hasCompositionHere, primaryCaret, lineInlays, inlayCursor, hasRowGhost && !ghostEmitted, resolvedGhostText.Offset))
                    break;

                char ch = rawLine[charPos];
                if (ch >= 0x80)
                    sliceAscii = false;

                int units = char.IsHighSurrogate(ch) && charPos + 1 < rawLine.Length && char.IsLowSurrogate(rawLine[charPos + 1]) ? 2 : 1;
                int bytes = units == 2 ? 4 : (ch < 0x80 ? 1 : (ch < 0x800 ? 2 : 3));
                int runeValue = units == 2 ? char.ConvertToUtf32(ch, rawLine[charPos + 1]) : ch;

                visualCol += DisplayMap.MeasureRuneColumns(new Rune(runeValue), visualCol, tabSize);
                charPos += units;
                relByte += bytes;
            }

            int sliceCharLen = charPos - sliceStartChar;
            int sliceByteLen = relByte - sliceStartRelByte;
            var subRuns = BuildCharacterRunsForStyledSlice(rawLine, sliceStartChar, sliceCharLen, sliceStartRelByte, styleRuns);
            if (!sliceAscii && HasMixedTypefaceRuns(subRuns))
                subRuns = ResolveCompositeFallbackRuns(rawLine, subRuns);

            foreach (var (subStart, subLen, subProps) in subRuns)
                nativeRuns.Add(new TextCharacters(rawLine.AsMemory(subStart, subLen), subProps));

            segments.Add(new SourceSegment(
                sourceIndex,
                sliceCharLen,
                sliceStartChar,
                sliceStartRelByte,
                sliceByteLen,
                sliceAscii,
                SegmentKind.DocumentText));
            sourceIndex += sliceCharLen;
        }

        EmitBoundaryVirtuals(relByte);

        if (includeVirtuals && row.HasCollapsedFold)
        {
            EmitPill(
                InlinePillKind.FoldBadge,
                row.CollapsedPlaceholder,
                relByte,
                Affinity.Backward,
                palette.FoldBadgeForeground,
                palette.FoldBadgeBackground,
                italic: false,
                hPad: 5.0,
                margin: 2.0);
        }

        TextLine formattedLine = nativeRuns.Count == 0
            ? TextFormatter.Current.FormatLine(new SingleRunTextSource(string.Empty, _defaultRunProps), 0, double.PositiveInfinity, _paragraphProps)!
            : TextFormatter.Current.FormatLine(new DirectRunsTextSource(nativeRuns), 0, double.PositiveInfinity, _paragraphProps)!;

        return new FormattedVisualRow(
            row,
            formattedLine,
            rawLine,
            isPureMonospaceAscii: false,
            CharAdvanceWidth,
            [.. segments],
            preeditCaretSourceIndex,
            pills.ToImmutable());
    }

    private static bool HasPendingBoundaryAt(
        ByteOffset atByte,
        bool hasComp,
        ByteOffset primaryCaret,
        List<InlayHint>? inlays,
        int inlayCursor,
        bool hasPendingGhost,
        ByteOffset ghostOffset)
    {
        if (hasComp && primaryCaret == atByte)
            return true;
        if (hasPendingGhost && ghostOffset == atByte)
            return true;
        if (inlays is not null && inlayCursor < inlays.Count && inlays[inlayCursor].Offset == atByte)
            return true;
        return false;
    }

    private List<(int CharStart, int CharLength, TextRunProperties Props)> BuildCharacterRunsForStyledSlice(
        string rawLine,
        int sliceCharStart,
        int sliceCharLen,
        int sliceRelByteStart,
        List<(int StartByte, int EndByte, ResolvedStyle Style)> styleRuns)
    {
        var runs = new List<(int CharStart, int CharLength, TextRunProperties Props)>(8);
        if (sliceCharLen <= 0)
            return runs;

        if (styleRuns.Count == 0)
        {
            runs.Add((sliceCharStart, sliceCharLen, _defaultRunProps));
            return runs;
        }

        int relByte = sliceRelByteStart;
        int charPos = sliceCharStart;
        int endChar = sliceCharStart + sliceCharLen;
        int styleCursor = 0;

        GenericTextRunProperties? currentProps = null;
        int runCharStart = sliceCharStart;
        int runCharLen = 0;

        while (charPos < endChar)
        {
            char ch = rawLine[charPos];
            int units = char.IsHighSurrogate(ch) && charPos + 1 < endChar && char.IsLowSurrogate(rawLine[charPos + 1]) ? 2 : 1;
            int bytes = units == 2 ? 4 : (ch < 0x80 ? 1 : (ch < 0x800 ? 2 : 3));

            while (styleCursor < styleRuns.Count && styleRuns[styleCursor].EndByte <= relByte)
                styleCursor++;

            GenericTextRunProperties props;
            if (styleCursor < styleRuns.Count &&
                relByte >= styleRuns[styleCursor].StartByte &&
                relByte < styleRuns[styleCursor].EndByte)
            {
                ResolvedStyle s = styleRuns[styleCursor].Style;
                props = GetOrCreateRunProps(s.Foreground, s.Background, s.Modifiers);
            }
            else
            {
                props = _defaultRunProps;
            }

            if (ReferenceEquals(props, currentProps))
            {
                runCharLen += units;
            }
            else
            {
                if (currentProps is not null && runCharLen > 0)
                    runs.Add((runCharStart, runCharLen, currentProps));
                currentProps = props;
                runCharStart = charPos;
                runCharLen = units;
            }

            charPos += units;
            relByte += bytes;
        }

        if (currentProps is not null && runCharLen > 0)
            runs.Add((runCharStart, runCharLen, currentProps));

        return runs;
    }

    private static ResolvedStyle LookupStyleAtRelByte(
        List<(int StartByte, int EndByte, ResolvedStyle Style)> styleRuns,
        int relByte,
        EditorPalette palette)
    {
        for (int i = 0; i < styleRuns.Count; i++)
        {
            var r = styleRuns[i];
            if (relByte < r.StartByte)
                break;
            if (relByte < r.EndByte)
                return r.Style;
        }
        return new ResolvedStyle(palette.Foreground, null, StyleModifiers.None);
    }

    private static void CollectRowStyleIntervals(
        Interval<ByteOffset> lineSpan,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers,
        ImmutableArray<DecorationLayer<DiagnosticSpan, DiagnosticPayload>> diagnosticLayers,
        ActiveLinkState activeLink,
        IReadOnlyDictionary<int, int>? bracketDepths,
        List<ByteStyleInterval> output)
    {
        output.Clear();
        int len = lineSpan.End - lineSpan.Start;
        if (len <= 0)
            return;

        foreach (DecorationLayer<StyleSpan, StylePayload> layer in styleLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;

            foreach (var (span, info) in layer.Tree.QueryOverlapping(lineSpan))
            {
                if (!span.TryIntersect(lineSpan, out Interval<ByteOffset> overlap) || overlap.IsEmpty)
                    continue;

                bool isBg = info.StyleClass == StyleClassId.DocumentHighlightRead ||
                            info.StyleClass == StyleClassId.DocumentHighlightWrite ||
                            info.StyleClass == StyleClassId.DiffAddedWord ||
                            info.StyleClass == StyleClassId.DiffDeletedWord;

                output.Add(new ByteStyleInterval(
                    overlap.Start - lineSpan.Start,
                    overlap.End - lineSpan.Start,
                    layer.Key.Priority,
                    info.StyleClass,
                    info.Modifiers,
                    IsBackgroundClass: isBg,
                    IsTagOnly: false,
                    RainbowDepth: -1));
            }
        }

        if (bracketDepths is { Count: > 0 })
        {
            int startVal = lineSpan.Start.Value;
            int endVal = lineSpan.End.Value;
            for (int absByte = startVal; absByte < endVal; absByte++)
            {
                if (bracketDepths.TryGetValue(absByte, out int depth))
                {
                    int local = absByte - startVal;
                    output.Add(new ByteStyleInterval(
                        local,
                        local + 1,
                        Priority: 400,
                        default,
                        StyleModifiers.None,
                        IsBackgroundClass: false,
                        IsTagOnly: false,
                        RainbowDepth: depth));
                }
            }
        }

        if (activeLink.Value is ActiveLinkSpan(var linkSpan) &&
            linkSpan.TryIntersect(lineSpan, out Interval<ByteOffset> linkOverlap) &&
            !linkOverlap.IsEmpty)
        {
            output.Add(new ByteStyleInterval(
                linkOverlap.Start - lineSpan.Start,
                linkOverlap.End - lineSpan.Start,
                Priority: 500,
                default,
                StyleModifiers.Underline,
                IsBackgroundClass: false,
                IsTagOnly: false,
                RainbowDepth: -2)); // -2 sentinel for LinkHoverForeground
        }

        foreach (DecorationLayer<DiagnosticSpan, DiagnosticPayload> layer in diagnosticLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;

            foreach (var (span, info) in layer.Tree.QueryOverlapping(lineSpan))
            {
                if (info.Tags == DiagnosticTag.None || !span.TryIntersect(lineSpan, out Interval<ByteOffset> overlap) || overlap.IsEmpty)
                    continue;

                StyleModifiers tagMods = StyleModifiers.None;
                if ((info.Tags & DiagnosticTag.Unnecessary) != 0)
                    tagMods |= StyleModifiers.Dimmed;
                if ((info.Tags & DiagnosticTag.Deprecated) != 0)
                    tagMods |= StyleModifiers.Strikethrough;

                output.Add(new ByteStyleInterval(
                    overlap.Start - lineSpan.Start,
                    overlap.End - lineSpan.Start,
                    Priority: 600,
                    default,
                    tagMods,
                    IsBackgroundClass: false,
                    IsTagOnly: true,
                    RainbowDepth: -1));
            }
        }
    }

    private static List<(int StartByte, int EndByte, ResolvedStyle Style)> ResolveSweepLineStyles(
        int lineByteLen,
        List<ByteStyleInterval> intervals,
        EditorPalette palette,
        List<int> boundaries)
    {
        var merged = new List<(int StartByte, int EndByte, ResolvedStyle Style)>(intervals.Count + 1);
        if (intervals.Count == 0 || lineByteLen <= 0)
            return merged;

        intervals.Sort(static (a, b) => a.Priority.CompareTo(b.Priority));

        boundaries.Clear();
        boundaries.Add(0);
        boundaries.Add(lineByteLen);
        for (int i = 0; i < intervals.Count; i++)
        {
            boundaries.Add(intervals[i].LocalStart);
            boundaries.Add(intervals[i].LocalEnd);
        }
        boundaries.Sort();

        ResolvedStyle defaultStyle = new(palette.Foreground, null, StyleModifiers.None);

        int prev = boundaries[0];
        for (int b = 1; b < boundaries.Count; b++)
        {
            int cur = boundaries[b];
            if (cur <= prev)
                continue;

            ResolvedStyle style = defaultStyle;
            for (int i = 0; i < intervals.Count; i++)
            {
                ByteStyleInterval item = intervals[i];
                if (item.LocalStart <= prev && item.LocalEnd >= cur)
                {
                    if (item.IsTagOnly)
                    {
                        style = style with { Modifiers = style.Modifiers | item.Modifiers };
                    }
                    else if (item.RainbowDepth == -2)
                    {
                        style = style with { Foreground = palette.LinkHoverForeground, Modifiers = style.Modifiers | item.Modifiers };
                    }
                    else if (item.RainbowDepth >= 0)
                    {
                        style = style with { Foreground = palette.ResolveRainbowBracketBrush(item.RainbowDepth) };
                    }
                    else if (item.IsBackgroundClass)
                    {
                        IBrush bg = item.StyleClass == StyleClassId.DocumentHighlightWrite
                            ? palette.DocumentHighlightWriteBackground
                            : item.StyleClass == StyleClassId.DiffAddedWord
                                ? palette.DiffAddedWordBackground
                                : item.StyleClass == StyleClassId.DiffDeletedWord
                                    ? palette.DiffDeletedWordBackground
                                    : palette.DocumentHighlightReadBackground;
                        style = style with { Background = bg, Modifiers = style.Modifiers | item.Modifiers };
                    }
                    else
                    {
                        style = style with
                        {
                            Foreground = palette.ResolveStyleBrush(item.StyleClass),
                            Modifiers = style.Modifiers | item.Modifiers
                        };
                    }
                }
            }

            if (style != defaultStyle)
            {
                if (merged.Count > 0 && merged[^1].EndByte == prev && merged[^1].Style == style)
                    merged[^1] = (merged[^1].StartByte, cur, style);
                else
                    merged.Add((prev, cur, style));
            }

            prev = cur;
        }

        return merged;
    }

    private ulong ComputeRowDecorationHash(
        DisplayRowDescriptor row,
        EditorSessionState state,
        bool hasGhostOnRow,
        GhostText rowGhost,
        IReadOnlyDictionary<int, int>? bracketDepths)
    {
        var hc = new HashCode();
        Interval<ByteOffset> span = row.VisibleByteSpan;

        if (row.HasCollapsedFold)
            hc.Add(row.CollapsedPlaceholder, StringComparer.Ordinal);

        foreach (DecorationLayer<StyleSpan, StylePayload> layer in state.Document.StyleLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;
            foreach (var (s, p) in layer.Tree.QueryOverlapping(span))
            {
                if (s.TryIntersect(span, out Interval<ByteOffset> ov) && !ov.IsEmpty)
                    hc.Add((ov.Start - span.Start, ov.End - span.Start, layer.Key.Priority, p.StyleClass.Name, p.Modifiers));
            }
        }

        foreach (DecorationLayer<DiagnosticSpan, DiagnosticPayload> layer in state.Document.DiagnosticLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;
            foreach (var (s, p) in layer.Tree.QueryOverlapping(span))
            {
                if (p.Tags != DiagnosticTag.None && s.TryIntersect(span, out Interval<ByteOffset> ov) && !ov.IsEmpty)
                    hc.Add((ov.Start - span.Start, ov.End - span.Start, p.Tags));
            }
        }

        if (state.ActiveLink.Value is ActiveLinkSpan(var linkSpan) &&
            linkSpan.TryIntersect(span, out Interval<ByteOffset> linkOv) &&
            !linkOv.IsEmpty)
        {
            hc.Add((linkOv.Start - span.Start, linkOv.End - span.Start, 0x7777));
        }

        if (bracketDepths is { Count: > 0 })
        {
            for (int b = span.Start.Value; b < span.End.Value; b++)
            {
                if (bracketDepths.TryGetValue(b, out int d))
                    hc.Add((b - span.Start.Value, d, 0x3333));
            }
        }

        if (!state.Document.InlayHints.IsEmpty)
        {
            foreach (var (hs, hp) in state.Document.InlayHints.QueryOverlapping(span))
            {
                if (hs.Start >= span.Start && hs.Start <= span.End)
                    hc.Add((hs.Start - span.Start, hp.Affinity, hp.Text, hp.Tag));
            }
        }

        if (hasGhostOnRow && rowGhost.Offset >= span.Start && rowGhost.Offset <= span.End)
            hc.Add((rowGhost.Offset - span.Start, rowGhost.Text));

        SelectionRange primary = state.Selections.Primary;
        if (state.Composition.Value is ActiveComposition { PreeditText.IsEmpty: false } comp &&
            primary.Head >= span.Start &&
            primary.Head <= span.End)
        {
            hc.Add((primary.Head - span.Start, comp.PreeditText.Hash, comp.CaretByteOffset));
        }

        uint h1 = (uint)hc.ToHashCode();
        return ((ulong)h1 << 32) | (h1 ^ 0x9E3779B9U);
    }

    internal static ulong ComputeSpanContentHash(Rope text, Interval<ByteOffset> span)
    {
        int remaining = span.End - span.Start;
        if (remaining <= 0)
            return 0UL;

        const ulong OffsetBasis = 14695981039346656037UL;
        const ulong Prime = 1099511628211UL;
        ulong hash = OffsetBasis;
        int cursor = span.Start.Value;

        while (remaining > 0)
        {
            var (chunkStart, chunkBytes) = text.ReadChunkAt(new ByteOffset(cursor));
            if (chunkBytes.IsEmpty)
                break;

            int localStart = cursor - chunkStart.Value;
            int take = Math.Min(remaining, chunkBytes.Length - localStart);
            ReadOnlySpan<byte> slice = chunkBytes.Span.Slice(localStart, take);
            for (int i = 0; i < slice.Length; i++)
            {
                hash ^= slice[i];
                hash *= Prime;
            }
            cursor += take;
            remaining -= take;
        }
        return hash;
    }

    private static string DecodeLineSpan(Rope text, Interval<ByteOffset> span, out bool isAscii)
    {
        int totalBytes = span.End - span.Start;
        if (totalBytes <= 0)
        {
            isAscii = true;
            return string.Empty;
        }

        int maxBytesToRead = Math.Min(totalBytes, MaxFormattedCharsPerLine * 4);
        var (firstStart, firstChunk) = text.ReadChunkAt(span.Start);
        int firstLocal = span.Start.Value - firstStart.Value;

        if (!firstChunk.IsEmpty && firstChunk.Length - firstLocal >= maxBytesToRead)
        {
            ReadOnlySpan<byte> direct = firstChunk.Span.Slice(firstLocal, maxBytesToRead);
            isAscii = Ascii.IsValid(direct);
            return Encoding.UTF8.GetString(direct);
        }

        byte[]? rented = maxBytesToRead > 1024 ? ArrayPool<byte>.Shared.Rent(maxBytesToRead) : null;
        Span<byte> buffer = rented is not null ? rented.AsSpan(0, maxBytesToRead) : stackalloc byte[maxBytesToRead];
        try
        {
            text.CopyBytes(new Interval<ByteOffset>(span.Start, span.Start + maxBytesToRead), buffer);
            isAscii = Ascii.IsValid(buffer);
            return Encoding.UTF8.GetString(buffer);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private GenericTextRunProperties GetOrCreateRunProps(
        IBrush foreground,
        IBrush? background,
        StyleModifiers modifiers)
    {
        var key = new RunPropsKey(foreground, background, modifiers);
        if (_runPropsCache.TryGetValue(key, out GenericTextRunProperties? cached))
            return cached;

        IBrush effectiveFg = (modifiers & StyleModifiers.Dimmed) != 0 ? DimBrush(foreground) : foreground;
        FontStyle fontStyle = (modifiers & StyleModifiers.Italic) != 0 ? FontStyle.Italic : Typeface.Style;
        FontWeight fontWeight = (modifiers & StyleModifiers.Bold) != 0 ? FontWeight.Bold : Typeface.Weight;
        Typeface tf = fontStyle == Typeface.Style && fontWeight == Typeface.Weight
            ? Typeface
            : new Typeface(Typeface.FontFamily, fontStyle, fontWeight);

        var created = new GenericTextRunProperties(
            tf,
            FontSize,
            textDecorations: ResolveTextDecorations(modifiers),
            foregroundBrush: effectiveFg,
            backgroundBrush: background);

        _runPropsCache[key] = created;
        return created;
    }

    private IBrush DimBrush(IBrush brush)
    {
        if (_dimBrushCache.TryGetValue(brush, out IBrush? cached))
            return cached;

        IBrush dimmed = brush is ISolidColorBrush solid
            ? new ImmutableSolidColorBrush(Color.FromArgb((byte)(solid.Color.A * 0.55), solid.Color.R, solid.Color.G, solid.Color.B))
            : brush;
        _dimBrushCache[brush] = dimmed;
        return dimmed;
    }

    private static TextDecorationCollection? ResolveTextDecorations(StyleModifiers modifiers)
    {
        bool u = (modifiers & StyleModifiers.Underline) != 0;
        bool s = (modifiers & StyleModifiers.Strikethrough) != 0;
        if (u && s) return UnderlineAndStrikeDecorations;
        if (u) return TextDecorations.Underline;
        if (s) return TextDecorations.Strikethrough;
        return null;
    }

    private static bool HasMixedTypefaceRuns(List<(int CharStart, int CharLength, TextRunProperties Props)> runs)
    {
        if (runs.Count < 2)
            return false;

        Typeface first = runs[0].Props.Typeface;
        for (int i = 1; i < runs.Count; i++)
        {
            if (runs[i].Props.Typeface != first)
                return true;
        }
        return false;
    }

    private static List<(int CharStart, int CharLength, TextRunProperties Props)> ResolveCompositeFallbackRuns(
        string text,
        List<(int CharStart, int CharLength, TextRunProperties Props)> runs)
    {
        FontManager fontManager = FontManager.Current;
        var resolved = new List<(int CharStart, int CharLength, TextRunProperties Props)>(runs.Count + 4);

        for (int r = 0; r < runs.Count; r++)
        {
            var (start, len, baseProps) = runs[r];
            if (len <= 0)
                continue;

            int end = Math.Min(start + len, text.Length);
            Typeface requested = baseProps.Typeface;
            if (!fontManager.TryGetGlyphTypeface(requested, out GlyphTypeface? primaryFace) || primaryFace is null)
            {
                resolved.Add((start, end - start, baseProps));
                continue;
            }

            int runStart = start;
            FontFamily? currentFamily = null;
            FontFamily? lastFallbackFamily = null;
            GlyphTypeface? lastFallbackFace = null;

            int idx = start;
            while (idx < end)
            {
                int charLen = char.IsHighSurrogate(text[idx]) && idx + 1 < end && char.IsLowSurrogate(text[idx + 1]) ? 2 : 1;
                int codepoint = charLen == 2 ? char.ConvertToUtf32(text[idx], text[idx + 1]) : text[idx];

                FontFamily targetFamily;
                if (codepoint <= 0x20 || primaryFace.CharacterToGlyphMap.TryGetGlyph(codepoint, out _))
                {
                    targetFamily = requested.FontFamily;
                }
                else if (lastFallbackFace is not null && lastFallbackFace.CharacterToGlyphMap.TryGetGlyph(codepoint, out _))
                {
                    targetFamily = lastFallbackFamily!;
                }
                else if (fontManager.TryMatchCharacter(
                    codepoint,
                    requested.Style,
                    requested.Weight,
                    requested.Stretch,
                    requested.FontFamily,
                    null,
                    out Typeface matched))
                {
                    targetFamily = matched.FontFamily;
                    lastFallbackFamily = targetFamily;
                    var matchedTypeface = new Typeface(targetFamily, requested.Style, requested.Weight, requested.Stretch);
                    fontManager.TryGetGlyphTypeface(matchedTypeface, out lastFallbackFace);
                }
                else
                {
                    targetFamily = requested.FontFamily;
                }

                if (currentFamily is null)
                {
                    currentFamily = targetFamily;
                }
                else if (!Equals(currentFamily, targetFamily))
                {
                    AppendResolvedRun(resolved, runStart, idx - runStart, baseProps, currentFamily);
                    runStart = idx;
                    currentFamily = targetFamily;
                }

                idx += charLen;
            }

            if (runStart < end)
                AppendResolvedRun(resolved, runStart, end - runStart, baseProps, currentFamily ?? requested.FontFamily);
        }

        return resolved;
    }

    private static void AppendResolvedRun(
        List<(int CharStart, int CharLength, TextRunProperties Props)> target,
        int charStart,
        int length,
        TextRunProperties baseProps,
        FontFamily resolvedFamily)
    {
        if (Equals(resolvedFamily, baseProps.Typeface.FontFamily))
        {
            target.Add((charStart, length, baseProps));
            return;
        }

        var resolvedTypeface = new Typeface(
            resolvedFamily,
            baseProps.Typeface.Style,
            baseProps.Typeface.Weight,
            baseProps.Typeface.Stretch);
        var resolvedProps = new GenericTextRunProperties(
            resolvedTypeface,
            baseProps.FontRenderingEmSize,
            baseProps.TextDecorations,
            baseProps.ForegroundBrush,
            baseProps.BackgroundBrush,
            baseProps.BaselineAlignment,
            baseProps.CultureInfo,
            baseProps.FontFeatures);
        target.Add((charStart, length, resolvedProps));
    }

    private sealed class SingleRunTextSource(string text, TextRunProperties props) : ITextSource
    {
        public TextRun GetTextRun(int textSourceIndex) =>
            textSourceIndex >= text.Length
                ? new TextEndOfParagraph()
                : new TextCharacters(text.AsMemory(textSourceIndex), props);
    }

    private sealed class NativeRunTextSource(
        string text,
        List<(int CharStart, int CharLength, TextRunProperties Props)> runs) : ITextSource
    {
        public TextRun GetTextRun(int textSourceIndex)
        {
            ReadOnlySpan<(int CharStart, int CharLength, TextRunProperties Props)> span = CollectionsMarshal.AsSpan(runs);
            for (int i = 0; i < span.Length; i++)
            {
                ref readonly var r = ref span[i];
                if (textSourceIndex >= r.CharStart && textSourceIndex < r.CharStart + r.CharLength)
                {
                    int offsetInRun = textSourceIndex - r.CharStart;
                    return new TextCharacters(
                        text.AsMemory(textSourceIndex, r.CharLength - offsetInRun),
                        r.Props);
                }
            }
            return new TextEndOfParagraph();
        }
    }

    private sealed class DirectRunsTextSource(List<TextRun> runs) : ITextSource
    {
        public TextRun GetTextRun(int textSourceIndex)
        {
            int acc = 0;
            for (int i = 0; i < runs.Count; i++)
            {
                TextRun run = runs[i];
                int len = run.Length;
                if (textSourceIndex == acc)
                    return run;
                if (textSourceIndex < acc + len && run is TextCharacters tc)
                    return new TextCharacters(tc.Text[(textSourceIndex - acc)..], tc.Properties);

                acc += len;
            }
            return new TextEndOfParagraph();
        }
    }
}
