using CsCheck;

using Noqaro.Controls.Markdown.Layout;
using Noqaro.Controls.Markdown.Markdig;
using Xunit;

namespace Noqaro.Controls.Markdown.Tests;

public sealed class MarkdownParserTests
{
    [Fact]
    public void Parses_FrontMatter_Outline_And_Toc()
    {
        const string md = """
            ---
            title: Help Home
            order: 5
            ---

            # Overview

            [TOC]

            ## Getting Started {#start}

            Hello world.
            """;

        var parser = new MarkdigIncrementalParser();
        var doc = parser.Parse(md);

        Assert.NotNull(doc.FrontMatter);
        Assert.Equal("Help Home", doc.FrontMatter.Properties["title"]);
        Assert.Equal(2, doc.Outline.Length);
        Assert.Equal("start", doc.Outline[1].AnchorId);
        Assert.Equal(2, doc.AnchorToBlockIndex["start"]);

        var toc = Assert.IsType<MdTocBlock>(doc.Blocks[1]);
        Assert.Equal(2, toc.Entries.Length);
    }

    [Fact]
    public void Parses_Admonitions_Tabs_Keys_And_CodeAnnotations()
    {
        const string md = """
            !!! warning "Careful"
                Press ++ctrl+shift+p++ now.

            ??? tip "Collapsed"
                Hidden body.

            === "Windows"
                Win body.

            === "macOS"
                Mac body.

            ```csharp title="Demo.cs" hl_lines="1 3-4" linenums="10"
            var a = 1; // (1)
            var b = 2;
            var c = 3;
            var d = 4;
            ```

            1. Explains line 1.
            """;

        var doc = new MarkdigIncrementalParser().Parse(md);

        var adm1 = Assert.IsType<MdAdmonitionBlock>(doc.Blocks[0]);
        Assert.Equal(MdAdmonitionKind.Warning, adm1.Kind);
        Assert.Equal("Careful", adm1.CustomTitle);
        Assert.False(adm1.IsCollapsible);
        var adm1Para = Assert.IsType<MdParagraphBlock>(adm1.Children[0]);
        Assert.Equal(3, adm1Para.Text.Atoms.OfType<MdKeycapAtom>().Count());

        var adm2 = Assert.IsType<MdAdmonitionBlock>(doc.Blocks[1]);
        Assert.Equal(MdAdmonitionKind.Tip, adm2.Kind);
        Assert.True(adm2.IsCollapsible);
        Assert.False(adm2.IsExpandedByDefault);

        var tabs = Assert.IsType<MdTabGroupBlock>(doc.Blocks[2]);
        Assert.Equal(2, tabs.Tabs.Length);
        Assert.Equal("Windows", tabs.Tabs[0].Title);
        Assert.Equal("macOS", tabs.Tabs[1].Title);

        var code = Assert.IsType<MdCodeBlock>(doc.Blocks[3]);
        Assert.Equal("Demo.cs", code.Title);
        Assert.Equal(10, code.StartLineNumber);
        Assert.Contains(1, code.HighlightedLines);
        Assert.Contains(3, code.HighlightedLines);
        Assert.Contains(4, code.HighlightedLines);
        Assert.Single(code.Annotations);
        Assert.Equal(1, code.Annotations[0].Number);
        Assert.Equal(0, code.Annotations[0].LineIndex);
        Assert.Equal("Explains line 1.", code.Annotations[0].Content.PlainText);
    }

    [Fact]
    public void Parses_Images_With_ThemeFilter_And_Caption()
    {
        const string md = """
            ![Diagram](assets/a.svg#only-dark "Dark Architecture")
            """;

        var doc = new MarkdigIncrementalParser().Parse(md);
        var img = Assert.IsType<MdImageBlock>(Assert.Single(doc.Blocks));
        Assert.Equal("assets/a.svg", img.Url);
        Assert.Equal("Diagram", img.Alt);
        Assert.Equal("Dark Architecture", img.Caption);
        Assert.Equal(MdImageThemeFilter.DarkOnly, img.ThemeFilter);
    }

    [Fact]
    public void Parses_Consecutive_Light_And_Dark_Images_In_Same_Paragraph()
    {
        const string md = """
            ![Arch](a-light.svg#only-light "Light")
            ![Arch](a-dark.svg#only-dark "Dark")
            """;

        var doc = new MarkdigIncrementalParser().Parse(md);
        Assert.Equal(2, doc.Blocks.Length);
        var light = Assert.IsType<MdImageBlock>(doc.Blocks[0]);
        var dark = Assert.IsType<MdImageBlock>(doc.Blocks[1]);
        Assert.Equal(MdImageThemeFilter.LightOnly, light.ThemeFilter);
        Assert.Equal(MdImageThemeFilter.DarkOnly, dark.ThemeFilter);
    }

    [Fact]
    public void Disables_RawHtml_Safely_Except_Whitelisted_Br()
    {
        const string md = "<script>alert(1)</script> and <kbd>Ctrl</kbd> line1<br>line2<BR />line3";
        var doc = new MarkdigIncrementalParser().Parse(md);
        var para = Assert.IsType<MdParagraphBlock>(Assert.Single(doc.Blocks));
        Assert.Contains("<script>", para.Text.PlainText);
        Assert.Contains("<kbd>", para.Text.PlainText);
        Assert.DoesNotContain(para.Text.Atoms, a => a is MdKeycapAtom);
        Assert.Contains("line1\nline2\nline3", para.Text.PlainText);
    }

    [Fact]
    public void Streaming_Preserves_Frozen_BlockIds_And_Heals_Unclosed_Delimiters()
    {
        string part1 = """
            # Title

            First paragraph with enough characters to make the prefix exceed the minimum split threshold cleanly and reliably.

            Second paragraph also adds more stable content before the streaming tail begins.

            """;

        var parser = new MarkdigIncrementalParser();
        var d1 = parser.Parse(part1 + "Streaming **bold", isStreaming: true);
        int frozenHeadingId = d1.Blocks[0].BlockId;
        var tail1 = Assert.IsType<MdParagraphBlock>(d1.Blocks[^1]);
        Assert.Contains(tail1.Text.StyleSpans, s => (s.Style & MdInlineStyle.Bold) != 0);

        var d2 = parser.Parse(part1 + "Streaming **bold**\n\n```csharp\nvar x = 1;", isStreaming: true);
        Assert.Equal(frozenHeadingId, d2.Blocks[0].BlockId);
        Assert.IsType<MdCodeBlock>(d2.Blocks[^1]);
    }

    [Fact]
    public void LivePreview_MiddleEdit_Preserves_Prefix_And_Suffix_BlockIds_And_SourceLines()
    {
        var parser = new MarkdigIncrementalParser();
        var v1 = parser.Parse("# Header\n\nMiddle V1\n\nFooter paragraph.");
        var v2 = parser.Parse("# Header\n\nMiddle V2 edited\n\nFooter paragraph.");

        Assert.Equal(3, v1.Blocks.Length);
        Assert.Equal(3, v2.Blocks.Length);
        Assert.Equal(v1.Blocks[0].BlockId, v2.Blocks[0].BlockId);
        Assert.NotEqual(v1.Blocks[1], v2.Blocks[1]);
        Assert.Equal(v1.Blocks[2].BlockId, v2.Blocks[2].BlockId);
        Assert.Equal(0, v2.Blocks[0].SourceStartLine);
        Assert.Equal(2, v2.Blocks[1].SourceStartLine);
        Assert.Equal(4, v2.Blocks[2].SourceStartLine);
    }

    [Fact]
    public void Streaming_StructuralEquality_Detects_Abbreviation_And_Footnote_Changes()
    {
        var parser = new MarkdigIncrementalParser();
        var partial = parser.Parse("Use VFS here[^1].\n\n*[VFS]: Vi", isStreaming: true);
        var full = parser.Parse("Use VFS here[^1].\n\n*[VFS]: Virtual File System\n\n[^1]: Note text.", isStreaming: false);

        var pPartial = Assert.IsType<MdParagraphBlock>(partial.Blocks[0]);
        var pFull = Assert.IsType<MdParagraphBlock>(full.Blocks[0]);

        Assert.NotEqual(pPartial, pFull);
        Assert.Equal("Virtual File System", Assert.Single(pFull.Text.Abbreviations).Expansion);
        Assert.Single(pFull.Text.FootnoteRefs);
    }

    [Fact]
    public void MarkdownSession_HorizontalScroll_Is_VisualOnly_Without_Relayout()
    {
        var session = new State.MarkdownSession();
        var inv1 = session.Dispatch(new State.SetHorizontalOffsetIntent(42, 120.0, 300.0));
        Assert.Equal(State.MarkdownInvalidationKind.VisualOnly, inv1.Kind);
        Assert.Equal(120.0, session.State.GetHorizontalOffset(42));

        var inv2 = session.Dispatch(new State.SetHorizontalOffsetIntent(42, 120.0, 300.0));
        Assert.Equal(State.MarkdownInvalidationKind.None, inv2.Kind);

        var inv3 = session.Dispatch(new State.ToggleAdmonitionIntent(7, false));
        Assert.Equal(State.MarkdownInvalidationKind.RelayoutBlock, inv3.Kind);
        Assert.Equal(7, inv3.BlockId);
    }

    [Fact]
    public void Parses_CardGrid_Attributes_And_Children()
    {
        const string md = """
            ::: card "User Guide" {icon=book href=user/index.md cols=2}
                Learn the **basics** and press ++Ctrl+K++.

            ::: card "System Settings" {icon=settings href=noqaro://settings/noqaro.workbench/system}
                Configure shell integration.
            """;

        var doc = MarkdigMarkdownParser.Parse(md);
        var grid = Assert.IsType<MdCardGridBlock>(Assert.Single(doc.Blocks));
        Assert.Equal(2, grid.FixedColumns);
        Assert.Equal(2, grid.Cards.Length);

        var first = grid.Cards[0];
        Assert.Equal("User Guide", first.Title);
        Assert.Equal("book", first.IconName);
        Assert.Equal("user/index.md", first.Href);
        Assert.Equal(MdLinkKind.Relative, first.LinkKind);
        Assert.Single(first.Children);

        var second = grid.Cards[1];
        Assert.Equal("System Settings", second.Title);
        Assert.Equal("noqaro://settings/noqaro.workbench/system", second.Href);
        Assert.Equal(MdLinkKind.AppScheme, second.LinkKind);
    }

    [Fact]
    public void Parses_Inline_And_Block_Mathematics_And_Heals_Streaming()
    {
        const string md = """
            Einstein wrote $E = mc^2$ in 1905.

            $$
            \int_0^\infty e^{-x^2}\,dx = \frac{\sqrt{\pi}}{2}
            $$
            """;

        var doc = MarkdigMarkdownParser.Parse(md);
        Assert.Equal(2, doc.Blocks.Length);

        var para = Assert.IsType<MdParagraphBlock>(doc.Blocks[0]);
        var mathAtom = Assert.Single(para.Text.Atoms.OfType<MdMathAtom>());
        Assert.Equal("E = mc^2", mathAtom.LaTeX);

        var mathBlock = Assert.IsType<MdMathBlock>(doc.Blocks[1]);
        Assert.Contains(@"\int_0^\infty", mathBlock.LaTeX, StringComparison.Ordinal);

        // Streaming healer closes unclosed $$ block cleanly
        var streamDoc = new MarkdigIncrementalParser().Parse("$$\n\\alpha + \\beta", isStreaming: true);
        var streamedMath = Assert.IsType<MdMathBlock>(Assert.Single(streamDoc.Blocks));
        Assert.Equal(@"\alpha + \beta", streamedMath.LaTeX);
    }

    [Fact]
    public void Parses_Inline_Images_Linked_Badges_And_External_Link_Glyph_Without_Copy_Pollution()
    {
        const string md = "Inline ![icon](a.svg#only-dark) and badge [![build](badge.svg)](https://example.com) plus [Docs](https://example.org).";
        var doc = MarkdigMarkdownParser.Parse(md);
        var para = Assert.IsType<MdParagraphBlock>(Assert.Single(doc.Blocks));

        var images = para.Text.Atoms.OfType<MdImageAtom>().ToList();
        Assert.Equal(2, images.Count);
        Assert.Equal("a.svg", images[0].Url);
        Assert.Equal("icon", images[0].Alt);
        Assert.Equal(MdImageThemeFilter.DarkOnly, images[0].ThemeFilter);
        Assert.Equal("badge.svg", images[1].Url);
        Assert.Equal("build", images[1].Alt);
        Assert.Equal(MdInlineStyle.Link, images[1].Style);

        // Pure image badge link omits the external arrow glyph; text link uses a dedicated non-copyable atom
        Assert.Single(para.Text.Atoms.OfType<MdExternalLinkGlyphAtom>());
        Assert.DoesNotContain("↗", para.Text.PlainText, StringComparison.Ordinal);
        Assert.Equal(2, para.Text.Links.Length);
    }

    [Fact]
    public void Parses_Table_Cell_Br_And_DefinitionList_Nested_Blocks()
    {
        const string md = """
            | Col A | Col B |
            | :--- | :--- |
            | Line 1<br>Line 2 | ![ok](ok.svg) |

            Term
            :   Summary line.

                ```json
                { "ok": true }
                ```

                $$
                x + y = z
                $$
            """;

        var doc = MarkdigMarkdownParser.Parse(md);
        Assert.Equal(2, doc.Blocks.Length);

        var table = Assert.IsType<MdTableBlock>(doc.Blocks[0]);
        Assert.Equal("Line 1\nLine 2", table.Rows[1].Cells[0].Content.PlainText);
        Assert.Single(table.Rows[1].Cells[1].Content.Atoms.OfType<MdImageAtom>());

        var defList = Assert.IsType<MdDefinitionListBlock>(doc.Blocks[1]);
        var item = Assert.Single(defList.Items);
        Assert.Equal(3, item.Definitions.Length);
        Assert.IsType<MdParagraphBlock>(item.Definitions[0]);
        var code = Assert.IsType<MdCodeBlock>(item.Definitions[1]);
        Assert.Equal("json", code.Language);
        Assert.IsType<MdMathBlock>(item.Definitions[2]);
    }

    [Fact]
    public void DefaultSyntaxHighlighter_Classifies_Multiple_Language_Families()
    {
        var hl = DefaultMarkdownSyntaxHighlighter.Instance;

        var jsonTokens = hl.Highlight("""{ "enabled": true, "count": 42 }""", "json");
        Assert.Contains(jsonTokens, t => t.Kind == CodeTokenKind.Property);
        Assert.Contains(jsonTokens, t => t.Kind == CodeTokenKind.Keyword);
        Assert.Contains(jsonTokens, t => t.Kind == CodeTokenKind.Number);

        var xmlTokens = hl.Highlight("""<Button Content="OK" />""", "axaml");
        Assert.Contains(xmlTokens, t => t.Kind == CodeTokenKind.Keyword);
        Assert.Contains(xmlTokens, t => t.Kind == CodeTokenKind.Property);
        Assert.Contains(xmlTokens, t => t.Kind == CodeTokenKind.String);

        var csTokens = hl.Highlight("public sealed class Foo { void Bar() {} }", "csharp");
        Assert.Contains(csTokens, t => t.Kind == CodeTokenKind.Keyword);
        Assert.Contains(csTokens, t => t.Kind == CodeTokenKind.Type);
        Assert.Contains(csTokens, t => t.Kind == CodeTokenKind.Function);

        var diffTokens = hl.Highlight("@@ -1 +1 @@\n-old\n+new", "diff");
        Assert.Contains(diffTokens, t => t.Kind == CodeTokenKind.Type);
        Assert.Contains(diffTokens, t => t.Kind == CodeTokenKind.Keyword);
        Assert.Contains(diffTokens, t => t.Kind == CodeTokenKind.String);
    }
}
