using Avalonia.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class NumericAndEmptyStatePage : GalleryPageView
{
    public NumericAndEmptyStatePage()
        : base(
            "NumericUpDown & EmptyState",
            "Inputs & Selection",
            "IntUI SpinBox 主题与官方三段式 EmptyState（原因、主操作链接、快捷键提示）。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var standard = new NumericUpDown { Value = 10, Minimum = 0, Maximum = 100, Width = 140 };
        var slim = new NumericUpDown { Classes = { "slim" }, Value = 42, Width = 140 };

        var empty = new EmptyState
        {
            Text = "No items to display",
            Description = "Add a configuration or open a folder to get started.",
            ActionText = "Create Configuration",
            ShortcutHint = "Ctrl+N",
            HelpText = "Learn more",
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("NumericUpDown (SpinBox)", GallerySectionHelper.WrapRow(standard, slim)),
            GallerySectionHelper.Section("EmptyState", GallerySectionHelper.PanelFrame(empty)));
    }

    private const string DocsMarkdown = """
        ```xaml
        <NumericUpDown Classes="slim" Value="10" Minimum="0" Maximum="100" />
        <jewel:EmptyState Text="No items" ActionText="Add item" ShortcutHint="Ctrl+N" />
        ```
        """;
}
