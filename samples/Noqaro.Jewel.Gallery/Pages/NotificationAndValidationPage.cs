using Avalonia.Controls;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class NotificationAndValidationPage : GalleryPageView
{
    public NotificationAndValidationPage()
        : base(
            "NotificationBalloon & Validation",
            "Feedback & Content",
            "右下角通知气泡与基于 OutlineAssist 的字段级校验悬浮提示。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var errorBox = new TextBox { Text = "invalid-port", Width = 220 };
        OutlineAssist.SetOutline(errorBox, OutlineKind.Error);
        OutlineAssist.SetValidationMessage(errorBox, "Port must be between 1 and 65535.");

        var warnBox = new TextBox { Text = "http://example.com", Width = 220 };
        OutlineAssist.SetOutline(warnBox, OutlineKind.Warning);
        OutlineAssist.SetValidationMessage(warnBox, "Unencrypted HTTP endpoint.");

        var infoBalloon = new NotificationBalloon
        {
            Severity = BannerSeverity.Success,
            Title = "Build Succeeded",
            Message = "All 3 targets compiled without warnings.",
            SourceText = "Noqaro.Shell",
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("字段校验提示 (聚焦或悬停显示)", GallerySectionHelper.WrapRow(errorBox, warnBox)),
            GallerySectionHelper.Section("NotificationBalloon", infoBalloon));
    }

    private const string DocsMarkdown = """
        ```csharp
        OutlineAssist.SetOutline(textBox, OutlineKind.Error);
        OutlineAssist.SetValidationMessage(textBox, "Invalid input");
        ```
        """;
}
