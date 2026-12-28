using Noqaro.Controls.Editor;
using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Features.TextEditor;

public enum TextLineNumberMode
{
    Regular = 0,
    Relative = 1,
    Hidden = 2
}

public static class TextEditorSettings
{
    private static ExtensionId Owner => HostContract.WorkbenchOwner;

    public static readonly Setting<double> FontSize = new(
        Owner,
        "text-editor.font-size",
        13.5);

    public static readonly Setting<double> LineHeight = new(
        Owner,
        "text-editor.line-height",
        1.45);

    public static readonly Setting<TextLineNumberMode> LineNumbers = new(
        Owner,
        "text-editor.line-numbers",
        TextLineNumberMode.Regular);

    public static readonly Setting<bool> ShowIndentGuides = new(
        Owner,
        "text-editor.indent-guides",
        true);

    public static readonly Setting<bool> ShowWhitespace = new(
        Owner,
        "text-editor.show-whitespace",
        false);

    public static readonly Setting<bool> HighlightActiveLine = new(
        Owner,
        "text-editor.highlight-active-line",
        true);

    public static readonly Setting<bool> InsertSpaces = new(
        Owner,
        "text-editor.insert-spaces",
        true);

    public static readonly Setting<int> TabSize = new(
        Owner,
        "text-editor.tab-size",
        4);

    public static readonly Setting<bool> AutoClosePairs = new(
        Owner,
        "text-editor.auto-close-pairs",
        true);

    public static readonly Setting<EditorWrapMode> WordWrap = new(
        Owner,
        "text-editor.word-wrap",
        EditorWrapMode.Off);

    public static readonly Setting<int> WordWrapColumn = new(
        Owner,
        "text-editor.word-wrap-column",
        100);
}
