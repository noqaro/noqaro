using Avalonia.Controls;
using Avalonia.Media;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class TextAreaPage : GalleryPageView
{
    public TextAreaPage()
        : base(
            "TextArea",
            "Inputs & Selection",
            "多行文本输入域（TextBox AcceptsReturn=\"True\"）。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        const string sample = "First line\nSecond line\nThird line\nFourth line";

        var warn = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = "Line exceeds 72 chars.", Width = 190, Height = 110 };
        OutlineAssist.SetOutline(warn, OutlineKind.Warning);

        var err = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = "Syntax error at line 2.", Width = 190, Height = 110 };
        OutlineAssist.SetOutline(err, OutlineKind.Error);

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("多行状态", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("Editable", new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = sample, Width = 190, Height = 110 }),
                GallerySectionHelper.Labeled("Warning", warn),
                GallerySectionHelper.Labeled("Error", err),
                GallerySectionHelper.Labeled("ReadOnly", new TextBox { AcceptsReturn = true, IsReadOnly = true, Text = sample, Width = 190, Height = 110 }),
                GallerySectionHelper.Labeled("Undecorated", new TextBox { AcceptsReturn = true, Classes = { "undecorated" }, Text = sample, Width = 190, Height = 110 }))));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <TextBox AcceptsReturn="True"
                 TextWrapping="Wrap"
                 Height="120"
                 PlaceholderText="Release notes..." />
        ```
        """;
}
