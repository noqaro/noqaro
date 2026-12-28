using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Noqaro.Jewel.Themes;

namespace Noqaro.Jewel.Controls;

public class SpeedSearchHighlightText : TextBlock
{
    private static readonly IImmutableSolidColorBrush DefaultLightMatchForeground =
        new ImmutableSolidColorBrush(Color.Parse("#323232"));

    private static readonly IImmutableSolidColorBrush DefaultDarkMatchForeground =
        new ImmutableSolidColorBrush(Color.Parse("#000000"));
    public static readonly StyledProperty<string?> SourceTextProperty =
        AvaloniaProperty.Register<SpeedSearchHighlightText, string?>(nameof(SourceText));

    public static readonly StyledProperty<string?> HighlightQueryProperty =
        AvaloniaProperty.Register<SpeedSearchHighlightText, string?>(nameof(HighlightQuery));

    public static readonly StyledProperty<IBrush?> HighlightBackgroundProperty =
        AvaloniaProperty.Register<SpeedSearchHighlightText, IBrush?>(nameof(HighlightBackground));

    static SpeedSearchHighlightText()
    {
        SourceTextProperty.Changed.AddClassHandler<SpeedSearchHighlightText>((c, _) => c.RebuildInlines());
        HighlightQueryProperty.Changed.AddClassHandler<SpeedSearchHighlightText>((c, _) => c.RebuildInlines());
        HighlightBackgroundProperty.Changed.AddClassHandler<SpeedSearchHighlightText>((c, _) => c.RebuildInlines());
    }

    public string? SourceText
    {
        get => GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public string? HighlightQuery
    {
        get => GetValue(HighlightQueryProperty);
        set => SetValue(HighlightQueryProperty, value);
    }

    public IBrush? HighlightBackground
    {
        get => GetValue(HighlightBackgroundProperty);
        set => SetValue(HighlightBackgroundProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        RebuildInlines();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => RebuildInlines();

    private void RebuildInlines()
    {
        var text = SourceText ?? string.Empty;
        var query = HighlightQuery?.Trim();
        Inlines?.Clear();

        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(text))
        {
            Text = text;
            return;
        }

        var matchBg = HighlightBackground ?? this.TryFindJewelBrush("JewelSpeedSearchMatchBackgroundBrush");
        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var matchFg = this.TryFindJewelBrush("JewelSpeedSearchMatchForegroundBrush")
            ?? (isDark ? DefaultDarkMatchForeground : DefaultLightMatchForeground);

        var idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            Text = null;
            var inlines = Inlines ??= new InlineCollection();
            var pos = 0;

            while (idx >= 0)
            {
                if (idx > pos)
                {
                    inlines.Add(new Run(text[pos..idx]));
                }

                AddHighlightRun(inlines, text.Substring(idx, query.Length), matchFg, matchBg);
                pos = idx + query.Length;
                idx = pos < text.Length ? text.IndexOf(query, pos, StringComparison.OrdinalIgnoreCase) : -1;
            }

            if (pos < text.Length)
            {
                inlines.Add(new Run(text[pos..]));
            }

            return;
        }

        if (!TryMatchSubsequence(text, query, out var matchedIndices))
        {
            Text = text;
            return;
        }

        Text = null;
        var fuzzyInlines = Inlines ??= new InlineCollection();
        var cursor = 0;
        var spanIndex = 0;
        while (spanIndex < matchedIndices.Length)
        {
            var spanStart = matchedIndices[spanIndex];
            var spanEnd = spanStart + 1;
            while (spanIndex + 1 < matchedIndices.Length && matchedIndices[spanIndex + 1] == spanEnd)
            {
                spanIndex++;
                spanEnd++;
            }

            if (spanStart > cursor)
            {
                fuzzyInlines.Add(new Run(text[cursor..spanStart]));
            }

            AddHighlightRun(fuzzyInlines, text[spanStart..spanEnd], matchFg, matchBg);
            cursor = spanEnd;
            spanIndex++;
        }

        if (cursor < text.Length)
        {
            fuzzyInlines.Add(new Run(text[cursor..]));
        }
    }

    private static void AddHighlightRun(InlineCollection inlines, string segment, IBrush matchFg, IBrush? matchBg)
    {
        var matchRun = new Run(segment)
        {
            Foreground = matchFg,
        };
        if (matchBg is not null)
        {
            matchRun.Background = matchBg;
        }

        inlines.Add(matchRun);
    }

    private static bool TryMatchSubsequence(string text, string query, out int[] matchedIndices)
    {
        if (query.Length > text.Length)
        {
            matchedIndices = [];
            return false;
        }

        // Compute rightmost feasible index for each query character so boundary selection never dead-ends.
        var latest = new int[query.Length];
        var ti = text.Length - 1;
        for (var qi = query.Length - 1; qi >= 0; qi--)
        {
            var target = char.ToUpperInvariant(query[qi]);
            while (ti >= 0 && char.ToUpperInvariant(text[ti]) != target)
            {
                ti--;
            }

            if (ti < 0)
            {
                matchedIndices = [];
                return false;
            }

            latest[qi] = ti;
            ti--;
        }

        matchedIndices = new int[query.Length];
        var searchStart = 0;
        for (var qi = 0; qi < query.Length; qi++)
        {
            var target = char.ToUpperInvariant(query[qi]);
            var limit = latest[qi];
            var best = -1;

            for (var i = searchStart; i <= limit; i++)
            {
                if (char.ToUpperInvariant(text[i]) != target)
                {
                    continue;
                }

                if (best < 0)
                {
                    best = i;
                }

                if (IsWordBoundary(text, i))
                {
                    best = i;
                    break;
                }
            }

            matchedIndices[qi] = best;
            searchStart = best + 1;
        }

        return true;
    }

    private static bool IsWordBoundary(string text, int index) =>
        index == 0 ||
        !char.IsLetterOrDigit(text[index - 1]) ||
        (char.IsUpper(text[index]) && char.IsLower(text[index - 1]));
}
