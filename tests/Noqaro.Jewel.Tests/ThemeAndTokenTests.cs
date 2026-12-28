using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Noqaro.Jewel.Themes;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class ThemeAndTokenTests
{
    [AvaloniaFact]
    public void JewelTheme_Resolves_Distinct_Light_And_Dark_Surface_Brushes()
    {
        var host = new Border();
        var lightPanel = Assert.IsAssignableFrom<ISolidColorBrush>(host.TryFindJewelBrush("JewelPanelBackgroundBrush", ThemeVariant.Light));
        var darkPanel = Assert.IsAssignableFrom<ISolidColorBrush>(host.TryFindJewelBrush("JewelPanelBackgroundBrush", ThemeVariant.Dark));

        Assert.NotEqual(lightPanel.Color, darkPanel.Color);
    }

    [AvaloniaFact]
    public void ThemeVariantScope_Overrides_Subtree_ThemeVariant()
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
        }

        var innerButton = new DropDownButton { Content = "Components", Classes = { "action" } };
        var darkScope = new ThemeVariantScope
        {
            RequestedThemeVariant = ThemeVariant.Dark,
            Child = innerButton,
        };

        var win = new Window { Content = darkScope, Width = 300, Height = 120 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ThemeVariant.Dark, innerButton.ActualThemeVariant);
        win.Close();
    }

    [AvaloniaFact]
    public void JewelFontCollection_Synthesizes_Oblique_For_NotoSansSC_And_Keeps_Native_Inter_Italic()
    {
        var cjkItalic = new Typeface(new FontFamily("fonts:Jewel#Noto Sans SC"), FontStyle.Italic, FontWeight.Normal);
        Assert.True(FontManager.Current.TryGetGlyphTypeface(cjkItalic, out var cjkFace));
        Assert.NotNull(cjkFace);
        Assert.True(
            cjkFace.Style is FontStyle.Italic or FontStyle.Oblique ||
            (cjkFace.FontSimulations & FontSimulations.Oblique) != 0,
            $"Expected synthetic oblique for Noto Sans SC italic, got Style={cjkFace.Style}, Simulations={cjkFace.FontSimulations}.");

        var interItalic = new Typeface(new FontFamily("fonts:Jewel#Inter"), FontStyle.Italic, FontWeight.Normal);
        Assert.True(FontManager.Current.TryGetGlyphTypeface(interItalic, out var interFace));
        Assert.NotNull(interFace);
        Assert.Equal(FontStyle.Italic, interFace.Style);
        Assert.Equal(FontSimulations.None, interFace.FontSimulations & FontSimulations.Oblique);

        // Verify CJK bold and bold-italic resolve to Bold weight (700) on Noto Sans SC
        var cjkBold = new Typeface(new FontFamily("fonts:Jewel#Noto Sans SC"), FontStyle.Normal, FontWeight.Bold);
        Assert.True(FontManager.Current.TryGetGlyphTypeface(cjkBold, out var cjkBoldFace));
        Assert.NotNull(cjkBoldFace);
        Assert.Equal(FontWeight.Bold, cjkBoldFace.Weight);

        var cjkBoldItalic = new Typeface(new FontFamily("fonts:Jewel#Noto Sans SC"), FontStyle.Italic, FontWeight.Bold);
        Assert.True(FontManager.Current.TryGetGlyphTypeface(cjkBoldItalic, out var cjkBoldItalicFace));
        Assert.NotNull(cjkBoldItalicFace);
        Assert.Equal(FontWeight.Bold, cjkBoldItalicFace.Weight);
        Assert.True((cjkBoldItalicFace.FontSimulations & FontSimulations.Oblique) != 0);

        // Verify fallback from DefaultFontFamily (Inter -> Noto Sans SC) preserves Bold weight and Oblique simulation for CJK characters
        // When Skia shaping is active, FontFamily.Default must resolve CJK characters to embedded Noto Sans SC
        // (preserving Bold weight and synthetic Oblique) rather than falling back to OS system fonts.
        if (string.Equals(Environment.GetEnvironmentVariable("NOQARO_HEADLESS_SKIA"), "1", StringComparison.Ordinal))
        {
            foreach (var (style, weight, expectOblique) in new[]
            {
                (FontStyle.Normal, FontWeight.Normal, false),
                (FontStyle.Normal, FontWeight.Bold, false),
                (FontStyle.Italic, FontWeight.Normal, true),
                (FontStyle.Italic, FontWeight.Bold, true),
            })
            {
                using var tl = new Avalonia.Media.TextFormatting.TextLayout(
                    "加粗斜体",
                    new Typeface(FontFamily.Default, style, weight),
                    14.5,
                    Brushes.White);
                var sr = Assert.Single(tl.TextLines.SelectMany(l => l.TextRuns).OfType<Avalonia.Media.TextFormatting.ShapedTextRun>());
                var g = sr.GlyphRun.GlyphTypeface;
                Assert.Equal("Noto Sans SC", g.FamilyName);
                Assert.Equal(weight, g.Weight);
                if (expectOblique)
                    Assert.True((g.FontSimulations & FontSimulations.Oblique) != 0);
            }
        }
    }

    [AvaloniaFact]
    public void JewelFontCollection_TryMatchCharacter_Before_TryGetGlyphTypeface_Preserves_Oblique()
    {
        // Calling TryMatchCharacter first on a fresh FontCollection exercises FontCollectionBase.BuildTypefaceWithSynthesis,
        // which would cache the upright face under (Italic, Weight) unless synthetic oblique faces were pre-warmed.
        var freshCollection = new Noqaro.Jewel.Fonts.JewelFontCollection();

        Assert.True(freshCollection.TryMatchCharacter(
            '斜',
            FontStyle.Italic,
            FontWeight.Normal,
            FontStretch.Normal,
            "Noto Sans SC",
            culture: null,
            out _));
        Assert.True(freshCollection.TryMatchCharacter(
            '粗',
            FontStyle.Italic,
            FontWeight.Bold,
            FontStretch.Normal,
            "Noto Sans SC",
            culture: null,
            out _));

        Assert.True(freshCollection.TryGetGlyphTypeface("Noto Sans SC", FontStyle.Italic, FontWeight.Normal, FontStretch.Normal, out var italicFace));
        Assert.NotNull(italicFace);
        Assert.True((italicFace.FontSimulations & FontSimulations.Oblique) != 0);

        Assert.True(freshCollection.TryGetGlyphTypeface("Noto Sans SC", FontStyle.Italic, FontWeight.Bold, FontStretch.Normal, out var boldItalicFace));
        Assert.NotNull(boldItalicFace);
        Assert.Equal(FontWeight.Bold, boldItalicFace.Weight);
        Assert.True((boldItalicFace.FontSimulations & FontSimulations.Oblique) != 0);
    }

    [AvaloniaFact]
    public void JewelFontCollection_Exposes_All_Embedded_Families_And_Loads_Typefaces_On_Demand()
    {
        using var collection = new Noqaro.Jewel.Fonts.JewelFontCollection();
        Assert.Equal(["Inter", "JetBrains Mono", "Noto Sans SC"], collection.Select(static f => f.Name));

        Assert.True(collection.TryGetGlyphTypeface("JetBrains Mono", FontStyle.Normal, FontWeight.Medium, FontStretch.Normal, out var monoMedium));
        Assert.NotNull(monoMedium);
        Assert.Equal(FontWeight.Medium, monoMedium.Weight);
        Assert.Equal(FontStyle.Normal, monoMedium.Style);

        Assert.True(collection.TryGetFamilyTypefaces("Noto Sans SC", out var cjkTypefaces));
        Assert.NotNull(cjkTypefaces);
        Assert.True(cjkTypefaces.Count >= 4);
    }
}
