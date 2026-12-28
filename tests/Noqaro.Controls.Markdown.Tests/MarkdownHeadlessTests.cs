using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;

using Noqaro.Controls.Markdown.Layout;
using Noqaro.Controls.Markdown.Markdig;
using Noqaro.Resvg;
using Noqaro.Resvg.Avalonia;
using Xunit;

namespace Noqaro.Controls.Markdown.Tests;

public sealed class MarkdownHeadlessTests
{
    [AvaloniaFact]
    public void Detached_Document_Assignment_Invalidates_Light_Palette_When_Attached_To_Dark_Window()
    {
        var view = new MarkdownDocumentView
        {
            Document = MarkdigMarkdownParser.Parse("# Heading\n\nText with `InlineCode`."),
        };

        // Simulate pre-attachment layout pass while Application theme is still Light/Default.
        view.Measure(new Avalonia.Size(500, 300));
        Assert.False(view.ResolvePalette().IsDark);

        var win = new Window
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark,
            Content = view,
            Width = 600,
            Height = 400,
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(view.ResolvePalette().IsDark);
        Assert.Same(MarkdownPalette.Dark.InlineCodeBackground, view.ResolvePalette().InlineCodeBackground);

        win.Close();
    }

    [AvaloniaFact]
    public void Repeated_Attach_And_Detach_Never_Throws_ObjectDisposedException()
    {
        var view = new MarkdownDocumentView
        {
            Document = MarkdigMarkdownParser.Parse("""
                # Title

                ![img](missing.png "Caption")

                Press ++ctrl+shift+p++ and `InlineCode`.
                """),
        };

        var win = new Window { Width = 600, Height = 400 };
        win.Show();

        for (int i = 0; i < 3; i++)
        {
            win.Content = view;
            Dispatcher.UIThread.RunJobs();
            win.Content = null;
            Dispatcher.UIThread.RunJobs();
        }

        win.Close();
    }

    [AvaloniaFact]
    public void AutoTable_Allocates_More_Width_To_Long_Identifier_Column()
    {
        const string md = """
            | 资源键 | 用途 |
            | :--- | :--- |
            | `JewelPanelBackgroundBrush` | 窗口背景 |
            | `JewelLayer0/1/2BackgroundBrush` | 底板分层 |
            """;

        var doc = new MarkdigIncrementalParser().Parse(md);
        var table = Assert.IsType<MdTableBlock>(Assert.Single(doc.Blocks));
        var widths = MarkdownLayoutEngine.SolveTableColumnWidths(table, 520, 16, MarkdownPalette.Dark, null);

        Assert.Equal(2, widths.Length);
        Assert.True(widths[0] > widths[1], $"Expected col 0 ({widths[0]}) > col 1 ({widths[1]}) for long identifier column.");
    }

    [AvaloniaFact]
    public void Wide_CodeBlock_Registers_HorizontalScrollRegion()
    {
        string longLine = "var x = \"This is a deliberately very long line of code that exceeds a narrow viewport width by a wide margin\";";
        var doc = new MarkdigIncrementalParser().Parse($"```csharp\n{longLine}\n```");
        var code = Assert.IsType<MdCodeBlock>(Assert.Single(doc.Blocks));

        var engine = new MarkdownLayoutEngine();
        using var layout = engine.MeasureBlock(
            code,
            320,
            MarkdownPalette.Dark,
            MarkdownLabels.Default,
            DefaultMarkdownSyntaxHighlighter.Instance,
            null,
            new MarkdownImageCache(),
            null,
            new State.MarkdownState(),
            1,
            static () => { },
            CancellationToken.None);

        var hsr = Assert.Single(layout.HorizontalScrollRegions);
        Assert.True(hsr.ContentWidth > hsr.ViewportBounds.Width);
    }

    [AvaloniaFact]
    public void Full_Document_Parses_All_Toc_Entries_And_Footnotes()
    {
        const string md = """
            # Main Title

            [TOC]

            ## Section One {#sec-one}

            Text with footnote[^1].

            ## Section Two

            More text[^2].

            [^1]: First note.
            [^2]: Second note.
            """;

        var doc = new MarkdigIncrementalParser().Parse(md);
        Assert.Equal(3, doc.Outline.Length);
        var toc = Assert.IsType<MdTocBlock>(doc.Blocks[1]);
        Assert.Equal(3, toc.Entries.Length);

        var p1 = Assert.IsType<MdParagraphBlock>(doc.Blocks[3]);
        Assert.Single(p1.Text.FootnoteRefs);
        Assert.Equal(1, p1.Text.FootnoteRefs[0].Index);

        var fnSection = Assert.IsType<MdFootnoteSectionBlock>(doc.Blocks[^1]);
        Assert.Equal(2, fnSection.Items.Length);
    }

    [AvaloniaFact]
    public void StronglyTyped_MdDocument_Create_Renders_Without_Markdig()
    {
        var doc = MdDocument.Create(
            new MdHeadingBlock(0, 1, "welcome", MdRichText.Plain("Welcome")),
            new MdTocBlock(0, []),
            new MdParagraphBlock(0, MdRichText.CreateBuilder()
                .Text("Press ")
                .Keys("Ctrl", "K")
                .Text(" or click ")
                .Link("Docs", "https://example.com")
                .Build()));

        Assert.Equal(3, doc.Blocks.Length);
        Assert.Single(doc.Outline);
        Assert.Single(Assert.IsType<MdTocBlock>(doc.Blocks[1]).Entries);

        var view = new MarkdownDocumentView { Document = doc };
        var win = new Window { Content = view, Width = 500, Height = 300 };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.DesiredSize.Height > 0);
        win.Close();
    }

    [AvaloniaFact]
    public void CardGrid_And_Math_Render_And_Fallback_Cleanly_In_Headless()
    {
        const string md = """
            ::: card "Quick Start" {href=user/index.md cols=2}
                Start using Noqaro in minutes.

            ::: card "Math Demo"
                Inline formula $a^2 + b^2 = c^2$ inside a card.

            $$
            \sum_{i=1}^{n} i = \frac{n(n+1)}{2}
            $$

            $$
            \invalid_command_xyz{
            $$
            """;

        var view = new MarkdownDocumentView { Document = MarkdigMarkdownParser.Parse(md) };
        var win = new Window { Content = view, Width = 720, Height = 500 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(view.DesiredSize.Height > 100);
        win.Close();
    }

    [AvaloniaFact]
    public void Resvg_Renders_Svg_With_Text_And_Rejects_Invalid_Input()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="160" height="48" viewBox="0 0 160 48">
              <rect x="4" y="4" width="152" height="40" rx="6" fill="#1971C2"/>
              <text x="80" y="29" text-anchor="middle" font-family="sans-serif" font-size="14" fill="#FFFFFF">工作区 Resvg</text>
            </svg>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(svg));
        using var bmp = ResvgBitmap.Render(ms, scale: 2f);
        Assert.NotNull(bmp);
        Assert.Equal(320, bmp.PixelSize.Width);
        Assert.Equal(96, bmp.PixelSize.Height);

        using var invalid = ResvgDocument.TryParse("<not-svg");
        Assert.Null(invalid);
    }

    [AvaloniaFact]
    public void AnimatedBitmap_Decodes_MultiFrame_Gif_And_Advances_Frames()
    {
        // Minimal valid 2x2 2-frame looping GIF89a (frame 0 = red, frame 1 = blue, 100ms each)
        byte[] gif =
        [
            0x47, 0x49, 0x46, 0x38, 0x39, 0x61, // GIF89a
            0x02, 0x00, 0x02, 0x00,             // 2x2
            0x91, 0x00, 0x00,                   // GCT flag, 4 colors
            0xFF, 0x00, 0x00,                   // Color 0: Red
            0x00, 0x00, 0xFF,                   // Color 1: Blue
            0x00, 0x00, 0x00,                   // Color 2
            0xFF, 0xFF, 0xFF,                   // Color 3
            // NETSCAPE2.0 loop forever extension
            0x21, 0xFF, 0x0B,
            0x4E, 0x45, 0x54, 0x53, 0x43, 0x41, 0x50, 0x45, 0x32, 0x2E, 0x30,
            0x03, 0x01, 0x00, 0x00, 0x00,
            // Frame 0 GCE (100ms = 10 * 10ms)
            0x21, 0xF9, 0x04, 0x04, 0x0A, 0x00, 0x00, 0x00,
            // Frame 0 Image Descriptor (2x2)
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x02, 0x00, 0x00,
            0x02, 0x02, 0x44, 0x01, 0x00,       // LZW min=2, 4 pixels of color 0
            // Frame 1 GCE (100ms = 10 * 10ms)
            0x21, 0xF9, 0x04, 0x04, 0x0A, 0x00, 0x00, 0x00,
            // Frame 1 Image Descriptor (2x2)
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x02, 0x00, 0x00,
            0x02, 0x02, 0x4C, 0x01, 0x00,       // LZW min=2, 4 pixels of color 1
            0x3B                                // Trailer
        ];

        using var anim = AnimatedBitmap.TryCreate(gif);
        Assert.NotNull(anim);
        Assert.Equal(2, anim.FrameCount);
        Assert.Equal(200, anim.TotalDurationMs);
        Assert.Equal(new Avalonia.Size(2, 2), anim.PixelSize);

        var frame0 = anim.GetFrameAt(0, out int delay0);
        Assert.NotNull(frame0);
        Assert.InRange(delay0, 16, 100);

        var frame1 = anim.GetFrameAt(120, out int delay1);
        Assert.NotNull(frame1);
        Assert.InRange(delay1, 16, 100);

        Assert.Null(AnimatedBitmap.TryCreate(Encoding.UTF8.GetBytes("not-a-gif")));
    }

    [AvaloniaFact]
    public void ImageLightbox_Opens_On_OverlayLayer_And_Closes_Cleanly()
    {
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='64' height='48'><rect width='64' height='48' fill='#1971C2'/></svg>";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(svg));
        using var bmp = ResvgBitmap.Render(ms, scale: 1f);
        Assert.NotNull(bmp);

        var view = new MarkdownDocumentView { Document = MarkdigMarkdownParser.Parse("# Preview") };
        var win = new Window
        {
            Template = new Avalonia.Controls.Templates.FuncControlTemplate<Window>((w, ns) =>
            {
                var presenter = new Avalonia.Controls.Presenters.ContentPresenter
                {
                    Name = "PART_ContentPresenter",
                    [!Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = w[!ContentControl.ContentProperty],
                };
                ns.Register("PART_ContentPresenter", presenter);
                var vlm = new Avalonia.Controls.Primitives.VisualLayerManager
                {
                    Name = "PART_VisualLayerManager",
                    Child = presenter,
                };
                ns.Register("PART_VisualLayerManager", vlm);
                return vlm;
            }),
            Content = view,
            Width = 800,
            Height = 600,
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var overlay = Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(view);
        Assert.NotNull(overlay);

        bool closed = false;
        var lightbox = MarkdownImageLightbox.TryShow(view, bmp, animated: null, title: "Sample", onClosed: () => closed = true);
        Assert.NotNull(lightbox);
        Assert.Contains(lightbox, overlay.Children);

        lightbox.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
        Assert.DoesNotContain(lightbox, overlay.Children);
        win.Close();
    }

    [AvaloniaFact]
    public void Selection_Strips_ExternalLinkGlyph_And_Footnotes_Provide_SubAnchors_And_Return_Hotspots()
    {
        const string md = """
            Visit [Docs](https://example.com) and check note[^1] and note[^2].

            [^1]: First footnote body.
            [^2]: Second footnote body.
            """;

        var doc = MarkdigMarkdownParser.Parse(md);
        var view = new MarkdownDocumentView
        {
            Document = doc,
            MonoFontFamily = new Avalonia.Media.FontFamily("Consolas"),
        };
        var win = new Window { Content = view, Width = 640, Height = 400 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        view.SelectAll();
        string selected = view.GetSelectedText();
        Assert.Contains("Visit Docs", selected, StringComparison.Ordinal);
        Assert.DoesNotContain("↗", selected, StringComparison.Ordinal);

        var fnBlock = Assert.IsType<MdFootnoteSectionBlock>(doc.Blocks[^1]);
        var fn1Para = Assert.IsType<MdParagraphBlock>(fnBlock.Items[0].Children[0]);
        Assert.Empty(fn1Para.Text.FootnoteRefs);
        Assert.DoesNotContain("[1]", fn1Para.Text.PlainText, StringComparison.Ordinal);

        var engine = new MarkdownLayoutEngine();
        using var layout = engine.MeasureBlock(
            fnBlock,
            600,
            MarkdownPalette.Dark,
            MarkdownLabels.Default,
            DefaultMarkdownSyntaxHighlighter.Instance,
            null,
            new MarkdownImageCache(),
            null,
            new State.MarkdownState(),
            1,
            static () => { },
            CancellationToken.None);

        Assert.True(layout.SubAnchorOffsets.ContainsKey("fn:1"));
        Assert.True(layout.SubAnchorOffsets.ContainsKey("fn:2"));
        Assert.True(layout.SubAnchorOffsets["fn:2"] > layout.SubAnchorOffsets["fn:1"]);
        Assert.Equal(2, layout.Hotspots.Count(h => h.Kind == HotspotKind.FootnoteReturn));

        view.ScrollToFootnote(2);
        win.Close();
    }
}
