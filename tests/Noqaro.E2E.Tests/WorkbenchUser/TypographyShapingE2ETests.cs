using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Controls.Editor;
using Noqaro.Controls.Markdown;
using Noqaro.Controls.Markdown.Markdig;
using Noqaro.Jewel.Fonts;
using Noqaro.Text;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class TypographyShapingE2ETests
{
    [AvaloniaFact]
    public async Task MarkdownDocumentView_Shapes_Embedded_NotoSansSC_Bold_And_Oblique()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("NOQARO_HEADLESS_SKIA"), "1", StringComparison.Ordinal))
            return;

        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        const string sample = """
            ## 1. 行内语义、快捷键与图标

            正文支持 **加粗控件名**、*斜体*、***粗斜体***、~~删除线~~、==荧光高亮==、上标^2^、下标~0~ 以及行内代码 `MarkdownDocumentView`。

            English **Bold**, *Italic*, ***BoldItalic***, ~~Strike~~, and `InlineCode`.
            """;

        var doc = MarkdigMarkdownParser.Parse(sample);
        var view = new MarkdownDocumentView
        {
            Document = doc,
            BodyFontFamily = new FontFamily(JewelAppBuilderExtensions.DefaultFontFamilyName),
            MonoFontFamily = new FontFamily(JewelAppBuilderExtensions.EditorFontFamilyName),
            MaxContentWidth = 760,
        };

        var win = new Window
        {
            Width = 820,
            Height = 260,
            Background = new SolidColorBrush(Color.Parse("#19191C")),
            Content = new Border
            {
                Padding = new Thickness(24, 18),
                Child = view,
            },
        };
        win.Show();
        await PumpSkiaFramesAsync(6);

        var para = Assert.IsType<MdParagraphBlock>(doc.Blocks[1]);
        var cacheField = typeof(MarkdownDocumentView).GetField("_blockCache", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var cache = (IDictionary)cacheField.GetValue(view)!;
        var blockLayout = cache[para.BlockId]!;
        var regions = (IEnumerable)blockLayout.GetType().GetProperty("TextRegions")!.GetValue(blockLayout)!;

        var runsByText = new Dictionary<string, GlyphTypeface>(StringComparer.Ordinal);
        foreach (var reg in regions)
        {
            var tl = (TextLayout)reg.GetType().GetProperty("Layout")!.GetValue(reg)!;
            foreach (var line in tl.TextLines)
            {
                foreach (var run in line.TextRuns)
                {
                    if (run is ShapedTextRun sr)
                        runsByText[sr.Text.ToString()] = sr.GlyphRun.GlyphTypeface;
                }
            }
        }

        Assert.Equal("Noto Sans SC", runsByText["加粗控件名"].FamilyName);
        Assert.Equal(FontWeight.Bold, runsByText["加粗控件名"].Weight);

        Assert.Equal("Noto Sans SC", runsByText["斜体"].FamilyName);
        Assert.Equal(FontWeight.Normal, runsByText["斜体"].Weight);
        Assert.True((runsByText["斜体"].FontSimulations & FontSimulations.Oblique) != 0);

        Assert.Equal("Noto Sans SC", runsByText["粗斜体"].FamilyName);
        Assert.Equal(FontWeight.Bold, runsByText["粗斜体"].Weight);
        Assert.True((runsByText["粗斜体"].FontSimulations & FontSimulations.Oblique) != 0);

        win.Close();
    }

    [AvaloniaFact]
    public async Task EditorView_Shapes_MixedLine_CJK_Normal_Bold_And_Italic()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("NOQARO_HEADLESS_SKIA"), "1", StringComparison.Ordinal))
            return;

        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        const string lineText = "var s = \"普通中文\"; // 粗体标注 斜体注释";
        static Interval<ByteOffset> ByteRangeOf(string source, string token)
        {
            int charIdx = source.IndexOf(token, StringComparison.Ordinal);
            Assert.True(charIdx >= 0);
            int byteStart = Encoding.UTF8.GetByteCount(source.AsSpan(0, charIdx));
            int byteLen = Encoding.UTF8.GetByteCount(token);
            return new Interval<ByteOffset>(new ByteOffset(byteStart), new ByteOffset(byteStart + byteLen));
        }

        using var session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(lineText));
        session.Document.SetStyleLayer(
            new LayerKey<StyleSpan>("test.cjk", 0),
            session.Current.Document.Bind(
            [
                new StyleSpan(ByteRangeOf(lineText, "普通中文"), StyleClassId.String, StyleModifiers.None),
                new StyleSpan(ByteRangeOf(lineText, "粗体标注"), StyleClassId.Keyword, StyleModifiers.Bold),
                new StyleSpan(ByteRangeOf(lineText, "斜体注释"), StyleClassId.Comment, StyleModifiers.Italic)
            ]));

        var view = new EditorView { Session = session };
        var win = new Window
        {
            Width = 760,
            Height = 200,
            Content = view,
        };
        win.Show();
        await PumpSkiaFramesAsync(6);

        var surface = view.GetVisualDescendants().First(v => v.GetType().Name == "EditorSurface");
        var rowCacheField = surface.GetType().GetField("_rowCache", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var rowCache = (IDictionary)rowCacheField.GetValue(surface)!;
        Assert.NotEmpty(rowCache);

        var runsByText = new Dictionary<string, GlyphTypeface>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in rowCache)
        {
            object cachedEntry = entry.Value!;
            object formattedRow = cachedEntry.GetType().GetProperty("Row")!.GetValue(cachedEntry)!;
            var textLine = (TextLine)formattedRow.GetType().GetProperty("TextLine")!.GetValue(formattedRow)!;
            foreach (var run in textLine.TextRuns)
            {
                if (run is ShapedTextRun sr)
                    runsByText[sr.Text.ToString()] = sr.GlyphRun.GlyphTypeface;
            }
        }

        Assert.Equal("Noto Sans SC", runsByText["普通中文"].FamilyName);
        Assert.Equal(FontWeight.Normal, runsByText["普通中文"].Weight);
        Assert.Equal(FontSimulations.None, runsByText["普通中文"].FontSimulations & FontSimulations.Oblique);

        Assert.Equal("Noto Sans SC", runsByText["粗体标注"].FamilyName);
        Assert.Equal(FontWeight.Bold, runsByText["粗体标注"].Weight);

        Assert.Equal("Noto Sans SC", runsByText["斜体注释"].FamilyName);
        Assert.Equal(FontWeight.Normal, runsByText["斜体注释"].Weight);
        Assert.True((runsByText["斜体注释"].FontSimulations & FontSimulations.Oblique) != 0);

        win.Close();
    }

    private static async Task PumpSkiaFramesAsync(int count)
    {
        for (int i = 0; i < count; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
