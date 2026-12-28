using System.Globalization;
using Noqaro.Controls.Markdown;
using Xunit;

namespace Noqaro.Controls.Markdown.Tests;

public sealed class MarkdownLocalizationTests
{
    [Fact]
    public void MarkdownLabels_FromCulture_ResolvesNeutralZhHansAndZhHantFallbackChains()
    {
        var en = MarkdownLabels.FromCulture(CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal("Note", en.Note);
        Assert.Equal("Copy", en.Copy);
        Assert.Equal("On this page", en.TocTitle);

        var zhCn = MarkdownLabels.FromCulture(CultureInfo.GetCultureInfo("zh-CN"));
        Assert.Equal("说明", zhCn.Note);
        Assert.Equal("复制", zhCn.Copy);
        Assert.Equal("本页目录", zhCn.TocTitle);

        var zhHant = MarkdownLabels.FromCulture(CultureInfo.GetCultureInfo("zh-Hant"));
        Assert.Equal("說明", zhHant.Note);
        Assert.Equal("複製", zhHant.Copy);
        Assert.Equal("本頁目錄", zhHant.TocTitle);

        var zhTw = MarkdownLabels.FromCulture(CultureInfo.GetCultureInfo("zh-TW"));
        Assert.Equal("說明", zhTw.Note);
        Assert.Equal("已複製", zhTw.Copied);
    }

    [Fact]
    public void MarkdownLocalization_CultureChange_NotifiesSubscribers()
    {
        var previous = MarkdownLocalization.Culture;
        CultureInfo? observed = null;
        using var sub = MarkdownLocalization.Subscribe(c => observed = c);
        try
        {
            var target = CultureInfo.GetCultureInfo("zh-Hant");
            MarkdownLocalization.Culture = target;
            Assert.Equal(target, observed);
            Assert.Equal("說明", MarkdownLabels.FromCulture().Note);
        }
        finally
        {
            MarkdownLocalization.Culture = previous;
        }
    }
}
