using System.Globalization;
using Noqaro.Controls.Editor;
using Xunit;

namespace Noqaro.Controls.Editor.Tests;

public sealed class EditorLocalizationTests
{
    [Fact]
    public void EditorLocalization_ResolvesNeutralZhHansAndZhHantFallbackChains()
    {
        var previous = EditorLocalization.Culture;
        try
        {
            EditorLocalization.Culture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("Find", EditorLocalization.SearchPlaceholder);
            Assert.Equal("Replace All", EditorLocalization.ReplaceAllButton);
            Assert.Equal("2 of 5", EditorLocalization.FormatSearchMatchCount(2, 5));

            EditorLocalization.Culture = CultureInfo.GetCultureInfo("zh-CN");
            Assert.Equal("查找", EditorLocalization.SearchPlaceholder);
            Assert.Equal("全部替换", EditorLocalization.ReplaceAllButton);
            Assert.Equal("共 3 个重载", EditorLocalization.FormatCompletionOverloads(3));

            EditorLocalization.Culture = CultureInfo.GetCultureInfo("zh-Hant");
            Assert.Equal("尋找", EditorLocalization.SearchPlaceholder);
            Assert.Equal("全部取代", EditorLocalization.ReplaceAllButton);

            // .NET parent-culture fallback: zh-TW and zh-HK resolve via zh-Hant satellite resources.
            EditorLocalization.Culture = CultureInfo.GetCultureInfo("zh-TW");
            Assert.Equal("尋找", EditorLocalization.SearchPlaceholder);
            Assert.Equal("無效正規表示式", EditorLocalization.SearchInvalidRegex);

            EditorLocalization.Culture = CultureInfo.GetCultureInfo("zh-HK");
            Assert.Equal("尋找", EditorLocalization.SearchPlaceholder);
        }
        finally
        {
            EditorLocalization.Culture = previous;
        }
    }
}
