using System.Text.Json;
using CsCheck;
using Noqaro.Extensibility;
using Noqaro.Jewel.Icons;
using Xunit;

namespace Noqaro.Tests;

public sealed class IconContractTests
{
    [Fact]
    public void AllIntellijIcons_MapBijectivelyToJewelAllIconsKeys()
    {
        var values = Enum.GetValues<IntellijIcon>();
        Assert.Equal(AllIconsKeys.All.Count, values.Length);
        Assert.DoesNotContain((IntellijIcon)0, values);

        foreach (var icon in values)
        {
            var key = AllIconsKeys.FromIndex((int)icon);
            Assert.NotNull(key);
            Assert.False(key.IsInlineSvg);
            Assert.False(string.IsNullOrWhiteSpace(key.Path));
        }

        Assert.Null(AllIconsKeys.FromIndex(0));
        Assert.Null(AllIconsKeys.FromIndex(-1));
        Assert.Null(AllIconsKeys.FromIndex(values.Length + 1));
    }

    [Fact]
    public void IconSource_DefaultAndNone_AreStructurallyEqual_AndJsonRoundTripPreservesAllVariants()
    {
        Assert.Equal(default, IconSource.None);
        Assert.Equal(default(IconSource).GetHashCode(), IconSource.None.GetHashCode());
        Assert.True(default(IconSource).IsNone);
        Assert.True(IconSource.None.IsNone);
        Assert.False(IconSource.None.IsSpecified);

        var allEnums = Enum.GetValues<IntellijIcon>();
        var intellijGen = Gen.Int[0, allEnums.Length - 1].Select(i => (IconSource)allEnums[i]);
        var svgLightOnlyGen = Gen.Int[1, 14].Select(r =>
            (IconSource)new SvgIcon($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\"><circle cx=\"8\" cy=\"8\" r=\"{r}\"/></svg>"));
        var svgDualThemeGen = Gen.Int[1, 14].Select(r =>
            (IconSource)new SvgIcon(
                $"<svg viewBox=\"0 0 16 16\"><rect width=\"{r}\" height=\"{r}\" fill=\"#6C707E\"/></svg>",
                $"<svg viewBox=\"0 0 16 16\"><rect width=\"{r}\" height=\"{r}\" fill=\"#CED0D6\"/></svg>"));
        var noneGen = Gen.Const(IconSource.None);

        Gen.OneOf(noneGen, intellijGen, svgLightOnlyGen, svgDualThemeGen).Sample(source =>
        {
            var json = JsonSerializer.Serialize(source);
            var roundTripped = JsonSerializer.Deserialize<IconSource>(json);
            Assert.Equal(source, roundTripped);
            Assert.Equal(source.IsNone, roundTripped.IsNone);
            Assert.Equal(source.IsSpecified, roundTripped.IsSpecified);
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("M2 2 L14 14")]
    [InlineData("avares://Noqaro.Jewel/Assets/Icons/expui/general/add.svg")]
    [InlineData("Assets/icon.png")]
    [InlineData("<div><svg viewBox=\"0 0 16 16\"></svg></div>")]
    [InlineData("<svg viewBox=\"0 0 16 16\"><path d=\"M0 0\"/>")]
    [InlineData("<svg viewBox=\"0 0 16 16\"><image href=\"foo.png\" width=\"16\" height=\"16\"/></svg>")]
    [InlineData("<svg viewBox=\"0 0 16 16\"><feImage xlink:href=\"foo.jpg\"/></svg>")]
    [InlineData("<svg viewBox=\"0 0 16 16\"><rect fill=\"url(data:image/png;base64,iVBORw0KGgo=)\"/></svg>")]
    public void SvgIcon_RejectsNonSvgMarkupPathsAndEmbeddedRasterImages(string invalidMarkup)
    {
        Assert.Throws<ArgumentException>(() => new SvgIcon(invalidMarkup));
        Assert.Throws<ArgumentException>(() => new SvgIcon("<svg viewBox=\"0 0 16 16\"><path d=\"M1 1\"/></svg>", invalidMarkup));
    }
}
