using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Metadata;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Noqaro.Jewel.Controls;

[PseudoClasses(":empty")]
public class Kbd : Control
{
    private static readonly ConcurrentDictionary<(string Keys, KbdDisplayStyle Style), (IReadOnlyList<KbdChord> Chords, string AccessibleName)> ParseCache = new();
    private const int MaxParseCacheEntries = 512;

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        Border.BackgroundProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<IBrush?> BorderBrushProperty =
        Border.BorderBrushProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<Thickness> BorderThicknessProperty =
        Border.BorderThicknessProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        Border.CornerRadiusProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<Thickness> PaddingProperty =
        Decorator.PaddingProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<FontWeight> FontWeightProperty =
        TextElement.FontWeightProperty.AddOwner<Kbd>();

    public static readonly StyledProperty<string?> KeysProperty =
        AvaloniaProperty.Register<Kbd, string?>(nameof(Keys));

    public static readonly StyledProperty<KeyGesture?> GestureProperty =
        AvaloniaProperty.Register<Kbd, KeyGesture?>(nameof(Gesture));

    public static readonly StyledProperty<KbdDisplayStyle> DisplayStyleProperty =
        AvaloniaProperty.Register<Kbd, KbdDisplayStyle>(nameof(DisplayStyle), KbdDisplayStyle.Auto);

    public static readonly StyledProperty<bool> ShowSeparatorProperty =
        AvaloniaProperty.Register<Kbd, bool>(nameof(ShowSeparator));

    public static readonly StyledProperty<string> SeparatorProperty =
        AvaloniaProperty.Register<Kbd, string>(nameof(Separator), "+");

    public static readonly StyledProperty<string?> ChordSeparatorProperty =
        AvaloniaProperty.Register<Kbd, string?>(nameof(ChordSeparator));

    public static readonly StyledProperty<double> KeyMinWidthProperty =
        AvaloniaProperty.Register<Kbd, double>(nameof(KeyMinWidth), 20.0);

    public static readonly StyledProperty<double> KeyMinHeightProperty =
        AvaloniaProperty.Register<Kbd, double>(nameof(KeyMinHeight), 20.0);

    public static readonly StyledProperty<double> KeySpacingProperty =
        AvaloniaProperty.Register<Kbd, double>(nameof(KeySpacing), 3.0);

    public static readonly StyledProperty<double> ChordSpacingProperty =
        AvaloniaProperty.Register<Kbd, double>(nameof(ChordSpacing), 8.0);

    public static readonly StyledProperty<IBrush?> SeparatorBrushProperty =
        AvaloniaProperty.Register<Kbd, IBrush?>(nameof(SeparatorBrush));

    public static readonly StyledProperty<BoxShadows> KeyBoxShadowProperty =
        AvaloniaProperty.Register<Kbd, BoxShadows>(nameof(KeyBoxShadow));

    private readonly record struct RenderToken(string Text, bool IsSeparator, double LeftMargin);
    private readonly record struct MeasuredSlot(FormattedText Formatted, Rect Bounds, bool IsSeparator);

    private RenderToken[] _tokens = [];
    private MeasuredSlot[] _slots = [];
    private Size _measuredSize;
    private bool _layoutDirty = true;
    private string? _lastAutoAccessibleName;

    static Kbd()
    {
        FocusableProperty.OverrideDefaultValue<Kbd>(false);
        IsHitTestVisibleProperty.OverrideDefaultValue<Kbd>(false);

        AffectsMeasure<Kbd>(
            KeysProperty,
            GestureProperty,
            DisplayStyleProperty,
            ShowSeparatorProperty,
            SeparatorProperty,
            ChordSeparatorProperty,
            KeySpacingProperty,
            ChordSpacingProperty,
            KeyMinWidthProperty,
            KeyMinHeightProperty,
            PaddingProperty,
            BorderThicknessProperty,
            FontFamilyProperty,
            FontSizeProperty,
            FontWeightProperty);

        AffectsRender<Kbd>(
            BackgroundProperty,
            BorderBrushProperty,
            CornerRadiusProperty,
            ForegroundProperty,
            SeparatorBrushProperty,
            KeyBoxShadowProperty);

        KeysProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k.RebuildTokens());
        GestureProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k.RebuildTokens());
        DisplayStyleProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k.RebuildTokens());
        ShowSeparatorProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k.RebuildTokens());
        SeparatorProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k.RebuildTokens());
        ChordSeparatorProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k.RebuildTokens());
        KeySpacingProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k.RebuildTokens());
        ChordSpacingProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k.RebuildTokens());

        KeyMinWidthProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k._layoutDirty = true);
        KeyMinHeightProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k._layoutDirty = true);
        PaddingProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k._layoutDirty = true);
        BorderThicknessProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k._layoutDirty = true);
        FontFamilyProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k._layoutDirty = true);
        FontSizeProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k._layoutDirty = true);
        FontWeightProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k._layoutDirty = true);
        FlowDirectionProperty.Changed.AddClassHandler<Kbd>(static (k, _) => k._layoutDirty = true);
    }

    public Kbd()
    {
        PseudoClasses.Set(":empty", true);
    }

    protected override Type StyleKeyOverride => typeof(Kbd);

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public IBrush? BorderBrush
    {
        get => GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    public Thickness BorderThickness
    {
        get => GetValue(BorderThicknessProperty);
        set => SetValue(BorderThicknessProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public Thickness Padding
    {
        get => GetValue(PaddingProperty);
        set => SetValue(PaddingProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public string? Keys
    {
        get => GetValue(KeysProperty);
        set => SetValue(KeysProperty, value);
    }

    public KeyGesture? Gesture
    {
        get => GetValue(GestureProperty);
        set => SetValue(GestureProperty, value);
    }

    public KbdDisplayStyle DisplayStyle
    {
        get => GetValue(DisplayStyleProperty);
        set => SetValue(DisplayStyleProperty, value);
    }

    public bool ShowSeparator
    {
        get => GetValue(ShowSeparatorProperty);
        set => SetValue(ShowSeparatorProperty, value);
    }

    public string Separator
    {
        get => GetValue(SeparatorProperty);
        set => SetValue(SeparatorProperty, value);
    }

    public string? ChordSeparator
    {
        get => GetValue(ChordSeparatorProperty);
        set => SetValue(ChordSeparatorProperty, value);
    }

    public double KeyMinWidth
    {
        get => GetValue(KeyMinWidthProperty);
        set => SetValue(KeyMinWidthProperty, value);
    }

    public double KeyMinHeight
    {
        get => GetValue(KeyMinHeightProperty);
        set => SetValue(KeyMinHeightProperty, value);
    }

    public double KeySpacing
    {
        get => GetValue(KeySpacingProperty);
        set => SetValue(KeySpacingProperty, value);
    }

    public double ChordSpacing
    {
        get => GetValue(ChordSpacingProperty);
        set => SetValue(ChordSpacingProperty, value);
    }

    public IBrush? SeparatorBrush
    {
        get => GetValue(SeparatorBrushProperty);
        set => SetValue(SeparatorBrushProperty, value);
    }

    public BoxShadows KeyBoxShadow
    {
        get => GetValue(KeyBoxShadowProperty);
        set => SetValue(KeyBoxShadowProperty, value);
    }

    internal int KeyCapCount => _tokens.Count(static t => !t.IsSeparator);

    internal int SeparatorCount => _tokens.Count(static t => t.IsSeparator);

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureLayout();
        return _measuredSize;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        EnsureLayout();

        if (_slots.Length == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var bg = Background;
        var borderBrush = BorderBrush;
        var bt = BorderThickness;
        var cr = CornerRadius;
        var pad = Padding;
        var fg = Foreground;
        var sepFg = SeparatorBrush ?? fg;
        var shadow = KeyBoxShadow;
        var stroke = Math.Max(0, bt.Left);
        var hasStroke = borderBrush is not null && stroke > 0;
        var pen = hasStroke ? new Pen(borderBrush, stroke) : null;
        var halfStroke = hasStroke ? stroke * 0.5 : 0.0;

        for (var i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            var y = (Bounds.Height - slot.Bounds.Height) * 0.5;
            var rect = new Rect(slot.Bounds.X, y, slot.Bounds.Width, slot.Bounds.Height);

            if (slot.IsSeparator)
            {
                if (sepFg is not null)
                {
                    slot.Formatted.SetForegroundBrush(sepFg);
                    context.DrawText(slot.Formatted, new Point(rect.X, (Bounds.Height - slot.Formatted.Height) * 0.5));
                }
                continue;
            }

            if (bg is not null || shadow.Count > 0)
            {
                var fillRect = halfStroke > 0 ? rect.Deflate(halfStroke) : rect;
                if (fillRect.Width > 0 && fillRect.Height > 0)
                {
                    var fillRadii = AdjustRadii(cr, -halfStroke);
                    context.DrawRectangle(bg, null, new RoundedRect(fillRect, fillRadii), shadow);
                }
            }

            if (pen is not null)
            {
                var strokeRect = rect.Deflate(halfStroke);
                if (strokeRect.Width > 0 && strokeRect.Height > 0)
                {
                    context.DrawRectangle(null, pen, new RoundedRect(strokeRect, AdjustRadii(cr, -halfStroke)));
                }
            }

            if (fg is not null)
            {
                slot.Formatted.SetForegroundBrush(fg);
                var innerLeft = rect.X + bt.Left + pad.Left;
                var innerTop = rect.Y + bt.Top + pad.Top;
                var innerWidth = Math.Max(0, rect.Width - bt.Left - bt.Right - pad.Left - pad.Right);
                var innerHeight = Math.Max(0, rect.Height - bt.Top - bt.Bottom - pad.Top - pad.Bottom);
                var textX = innerLeft + (innerWidth - slot.Formatted.Width) * 0.5;
                var textY = innerTop + (innerHeight - slot.Formatted.Height) * 0.5;
                context.DrawText(slot.Formatted, new Point(textX, textY));
            }
        }
    }

    private static CornerRadius AdjustRadii(CornerRadius cr, double delta) =>
        new(
            Math.Max(0, cr.TopLeft + delta),
            Math.Max(0, cr.TopRight + delta),
            Math.Max(0, cr.BottomRight + delta),
            Math.Max(0, cr.BottomLeft + delta));

    private static (IReadOnlyList<KbdChord> Chords, string AccessibleName) ResolveParsedKeys(
        string? keys,
        KbdDisplayStyle style)
    {
        if (string.IsNullOrWhiteSpace(keys))
            return ([], string.Empty);

        var cacheKey = (keys, style);
        if (ParseCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var chords = KeyGestureFormatter.Parse(keys, style);
        var entry = (chords, KeyGestureFormatter.BuildAccessibleName(chords));

        if (ParseCache.Count < MaxParseCacheEntries)
            ParseCache.TryAdd(cacheKey, entry);

        return entry;
    }

    private void RebuildTokens()
    {
        IReadOnlyList<KbdChord> chords;
        string accessibleName;
        if (Gesture is { } gesture)
        {
            chords = KeyGestureFormatter.Format(gesture, DisplayStyle);
            accessibleName = KeyGestureFormatter.BuildAccessibleName(chords);
        }
        else
        {
            (chords, accessibleName) = ResolveParsedKeys(Keys, DisplayStyle);
        }

        var isEmpty = chords.Count == 0;
        PseudoClasses.Set(":empty", isEmpty);
        SyncAccessibleName(accessibleName);

        if (isEmpty)
        {
            _tokens = [];
            _slots = [];
            _measuredSize = default;
            _layoutDirty = false;
            return;
        }

        var keySpacing = Math.Max(0, KeySpacing);
        var chordSpacing = Math.Max(0, ChordSpacing);
        var showSep = ShowSeparator && !string.IsNullOrEmpty(Separator);
        var hasChordSep = !string.IsNullOrWhiteSpace(ChordSeparator);

        var list = new List<RenderToken>(chords.Count * 3);
        for (var chordIndex = 0; chordIndex < chords.Count; chordIndex++)
        {
            if (chordIndex > 0 && hasChordSep)
                list.Add(new RenderToken(ChordSeparator!, IsSeparator: true, chordSpacing * 0.5));

            var chord = chords[chordIndex];
            for (var keyIndex = 0; keyIndex < chord.Keys.Count; keyIndex++)
            {
                if (keyIndex > 0 && showSep)
                    list.Add(new RenderToken(Separator, IsSeparator: true, keySpacing));

                var leftMargin = 0.0;
                if (keyIndex == 0 && chordIndex > 0)
                    leftMargin = hasChordSep ? chordSpacing * 0.5 : chordSpacing;
                else if (keyIndex > 0)
                    leftMargin = keySpacing;

                list.Add(new RenderToken(chord.Keys[keyIndex], IsSeparator: false, leftMargin));
            }
        }

        _tokens = [.. list];
        _layoutDirty = true;
    }

    private void EnsureLayout()
    {
        if (!_layoutDirty)
            return;

        _layoutDirty = false;
        if (_tokens.Length == 0)
        {
            _slots = [];
            _measuredSize = default;
            return;
        }

        var fontSize = FontSize > 0 ? FontSize : 12.0;
        var typeface = new Typeface(FontFamily, FontStyle.Normal, FontWeight);
        var pad = Padding;
        var bt = BorderThickness;
        var insetW = pad.Left + pad.Right + bt.Left + bt.Right;
        var insetH = pad.Top + pad.Bottom + bt.Top + bt.Bottom;
        var minW = Math.Max(0, KeyMinWidth);
        var minH = Math.Max(0, KeyMinHeight);

        var slots = new MeasuredSlot[_tokens.Length];
        var x = 0.0;
        var maxHeight = 0.0;

        for (var i = 0; i < _tokens.Length; i++)
        {
            var token = _tokens[i];
            x += token.LeftMargin;

            var ft = new FormattedText(
                token.Text,
                CultureInfo.CurrentUICulture,
                FlowDirection,
                typeface,
                fontSize,
                null);

            double w;
            double h;
            if (token.IsSeparator)
            {
                w = ft.Width;
                h = ft.Height;
            }
            else
            {
                w = Math.Max(minW, Math.Ceiling(ft.Width) + insetW);
                h = Math.Max(minH, Math.Ceiling(ft.Height) + insetH);
            }

            slots[i] = new MeasuredSlot(ft, new Rect(x, 0, w, h), token.IsSeparator);
            x += w;
            if (h > maxHeight)
                maxHeight = h;
        }

        _slots = slots;
        _measuredSize = new Size(x, maxHeight);
    }

    private void SyncAccessibleName(string accessibleName)
    {
        if (!IsSet(AutomationProperties.NameProperty) ||
            string.Equals(AutomationProperties.GetName(this), _lastAutoAccessibleName, StringComparison.Ordinal))
        {
            AutomationProperties.SetName(this, accessibleName);
            _lastAutoAccessibleName = accessibleName;
        }
    }
}
