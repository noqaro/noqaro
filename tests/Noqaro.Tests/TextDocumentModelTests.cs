using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.Controls.Editor;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Text;
using Noqaro.Workbench.Features.TextEditor;
using Xunit;

namespace Noqaro.Tests;

public sealed class TextDocumentModelTests
{
    static TextDocumentModelTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private sealed class NoopHostCallbacks : IDocumentHostCallbacks
    {
        public static NoopHostCallbacks Instance { get; } = new();
        public void SetTitle(LocalizedText? customTitle) { }
        public void SetContentReadOnly(bool isReadOnly) { }
    }

    private static DocumentActivation ActivateTextDocument(ResourceUri uri, TextDocumentContent content, bool isReadOnly = false)
    {
        var builder = new ExtensionBuilder(new ExtensionId("noqaro.test"));
        builder.AddDocument<TextDocument, TextDocumentFormat, TextDocumentContent>("text", new DocumentOptions
        {
            DisplayName = new LocalizationKey("doc-text")
        });

        var services = new ServiceCollection().BuildServiceProvider();
        return builder.RegisteredDocuments[0].Adapter.ActivateDocument(
            services,
            DocumentId.New(),
            uri,
            isReadOnly,
            content,
            NoopHostCallbacks.Instance);
    }

    [Fact]
    public async Task ReadAndWrite_GbkFile_AutoDetectsGb18030AndRoundTrips()
    {
        var ct = TestContext.Current.CancellationToken;
        var format = new TextDocumentFormat();
        var uri = ResourceUri.File("/legacy/notes.txt");
        var gbk = Encoding.GetEncoding("gb18030");
        var text = "这是一段使用 GBK 编码保存的中文脚本文本，用于测试自动编码识别与流式无损回写。\r\n第二行中文内容。";
        var originalBytes = gbk.GetBytes(text);

        using var input = new MemoryStream(originalBytes);
        var readResult = await format.ReadAsync(uri, input, ct);
        var content = Assert.IsType<DocumentRead<TextDocumentContent>>(readResult.Value).Content;

        Assert.Equal("gb18030", content.EncodingName);
        Assert.False(content.HasBom);
        Assert.Equal("这是一段使用 GBK 编码保存的中文脚本文本，用于测试自动编码识别与流式无损回写。\n第二行中文内容。", content.GetJoinedText());

        using var output = new MemoryStream();
        await format.WriteAsync(content, uri, output, ct);
        Assert.Equal(originalBytes, output.ToArray());
    }

    [Fact]
    public async Task ApplyChange_TransformsRopeDirectlyPreservesMetadataAndPreventsBranchingVersionCollision()
    {
        var uri = ResourceUri.File("/src/notes.txt");
        var initialRope = Rope.FromChars("int x = 1;\nint y = 2;\n");
        var initialContent = new TextDocumentContent(initialRope, "utf-8", HasBom: true, CrLfLineEnding.Instance);

        await using var activation = ActivateTextDocument(uri, initialContent);
        var doc = Assert.IsType<TextDocument>(activation.Document);
        var v0 = doc.Version.CurrentValue;
        Assert.True(v0.IsValid);

        var splice = new Splice(
            new ByteOffset(8),
            Rope.FromChars("1"),
            Rope.FromChars("42"));
        var changeSet = ChangeSet.Single(initialRope.ByteLength, splice);

        doc.ApplyChange(changeSet, "typing");
        var savedVersion = doc.Version.CurrentValue;

        Assert.NotEqual(v0, savedVersion);
        Assert.Equal("int x = 42;\nint y = 2;\n", doc.GetText());
        Assert.True(doc.HasBom.CurrentValue);
        Assert.Equal((TextLineEndingMode)CrLfLineEnding.Instance, doc.LineEnding.CurrentValue);

        doc.Undo();
        Assert.Equal(v0, doc.Version.CurrentValue);
        Assert.Equal("int x = 1;\nint y = 2;\n", doc.GetText());

        doc.ReplaceAll("int x = 99;\nint y = 2;\n");
        Assert.NotEqual(savedVersion, doc.Version.CurrentValue);
        Assert.NotEqual(v0, doc.Version.CurrentValue);
    }

    [Fact]
    public void DetectIndentation_DetectsTwoSpacesAndTabs()
    {
        var twoSpaceText = Rope.FromChars("section:\n  item1: a\n  nested:\n    item2: b\n");
        var (spaces2, width2) = TextDocument.DetectIndentation(twoSpaceText, fallbackInsertSpaces: true, fallbackTabSize: 4);
        Assert.True(spaces2);
        Assert.Equal(2, width2);

        var tabText = Rope.FromChars("root\n\tchild1\n\tchild2\n");
        var (useSpaces, tabWidth) = TextDocument.DetectIndentation(tabText, fallbackInsertSpaces: true, fallbackTabSize: 4);
        Assert.False(useSpaces);
        Assert.Equal(4, tabWidth);
    }

    [Fact]
    public async Task TextDocument_SharesBufferAcrossViewports()
    {
        var uri = ResourceUri.Untitled("Untitled-1");
        var initialContent = new TextDocumentContent(
            Rope.FromChars("hello\nworld\n"),
            "utf-8",
            HasBom: false,
            LfLineEnding.Instance);

        await using var activation = ActivateTextDocument(uri, initialContent);
        var doc = Assert.IsType<TextDocument>(activation.Document);

        using var viewportA = doc.AttachViewport();
        using var viewportB = doc.AttachViewport();
        Assert.Same(viewportA.Document, viewportB.Document);

        viewportA.Execute(new InsertText(Rope.FromChars("Header\n")));
        Assert.StartsWith("Header\n", viewportB.Current.Text.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TextDocument_UnifiedCrdtHistory_InterleavesMultiViewportEditsMetadataAndExportBoundaryWithoutDesync()
    {
        var uri = ResourceUri.File("/src/notes.txt");
        var initialContent = new TextDocumentContent(
            Rope.FromChars("abcd"),
            "utf-8",
            HasBom: false,
            LfLineEnding.Instance);

        await using var activation = ActivateTextDocument(uri, initialContent);
        var doc = Assert.IsType<TextDocument>(activation.Document);
        var v0 = doc.Version.CurrentValue;

        using var viewA = doc.AttachViewport();
        using var viewB = doc.AttachViewport();

        viewA.Execute(new SetSelections(SelectionSet.Caret(new ByteOffset(2))));
        viewA.Execute(new InsertText(Rope.FromChars("!")));
        viewA.Execute(new InsertText(Rope.FromChars("?")));
        var vAfterViewAType = doc.Version.CurrentValue;
        Assert.Equal("ab!?cd", doc.GetText());

        _ = ((IDocument<TextDocumentContent>)doc).ExportContent();
        viewA.Execute(new InsertText(Rope.FromChars("*")));
        var vAfterPostSaveType = doc.Version.CurrentValue;

        doc.SetEncoding("utf-16", hasBom: true);
        var vAfterEncoding = doc.Version.CurrentValue;

        viewB.Execute(new SetSelections(SelectionSet.Caret(new ByteOffset(7))));
        viewB.Execute(new InsertText(Rope.FromChars("~")));
        var vAfterViewB = doc.Version.CurrentValue;
        Assert.Equal("ab!?*cd~", doc.GetText());

        doc.Undo();
        Assert.Equal(vAfterEncoding, doc.Version.CurrentValue);
        doc.Undo();
        Assert.Equal(vAfterPostSaveType, doc.Version.CurrentValue);
        doc.Undo();
        Assert.Equal(vAfterViewAType, doc.Version.CurrentValue);
        doc.Undo();
        Assert.Equal(v0, doc.Version.CurrentValue);
        Assert.Equal("abcd", doc.GetText());

        doc.Redo();
        doc.Redo();
        doc.Redo();
        doc.Redo();
        Assert.Equal(vAfterViewB, doc.Version.CurrentValue);
        Assert.Equal("ab!?*cd~", doc.GetText());
    }
}
