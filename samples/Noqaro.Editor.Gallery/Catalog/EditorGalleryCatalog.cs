using Avalonia.Controls;
using Noqaro.Editor.Gallery.Pages;
using Noqaro.Jewel.Icons;

namespace Noqaro.Editor.Gallery.Catalog;

public enum EditorGalleryCategory
{
    Basics,
    Display,
    SearchAndDiff,
    Decorations,
    IntelligenceAndExtensibility
}

public sealed record EditorGalleryPageDescriptor(
    string Id,
    string Title,
    EditorGalleryCategory Category,
    string Keywords,
    IconKey Icon,
    Func<Control> Factory);

public static class EditorGalleryCatalog
{
    public static readonly IReadOnlyList<EditorGalleryCategory> Categories =
    [
        EditorGalleryCategory.Basics,
        EditorGalleryCategory.Display,
        EditorGalleryCategory.SearchAndDiff,
        EditorGalleryCategory.Decorations,
        EditorGalleryCategory.IntelligenceAndExtensibility
    ];

    public static string GetCategoryTitle(EditorGalleryCategory category) => category switch
    {
        EditorGalleryCategory.Basics => "基础编辑",
        EditorGalleryCategory.Display => "排版与导航",
        EditorGalleryCategory.SearchAndDiff => "搜索与差异",
        EditorGalleryCategory.Decorations => "装饰与行内扩展",
        EditorGalleryCategory.IntelligenceAndExtensibility => "代码智能与扩展",
        _ => category.ToString()
    };

    public static IconKey GetCategoryIcon(EditorGalleryCategory category) => category switch
    {
        EditorGalleryCategory.Basics => AllIconsKeys.General.Edit,
        EditorGalleryCategory.Display => AllIconsKeys.Actions.Preview,
        EditorGalleryCategory.SearchAndDiff => AllIconsKeys.General.Search,
        EditorGalleryCategory.Decorations => AllIconsKeys.CodeInsight.InlaySettings,
        EditorGalleryCategory.IntelligenceAndExtensibility => AllIconsKeys.Nodes.Plugin,
        _ => AllIconsKeys.Nodes.Folder
    };

    public static readonly IReadOnlyList<EditorGalleryPageDescriptor> AllPages =
    [
        new(
            "basic-editor",
            "基础编辑器",
            EditorGalleryCategory.Basics,
            "EditorView EditorSession TreeSitter 语法高亮 只读 字体 Tab",
            AllIconsKeys.General.Edit,
            () => new BasicEditorPage()),
        new(
            "multi-caret",
            "多游标与行操作",
            EditorGalleryCategory.Basics,
            "MultiCaret 多光标 列选择 矩形选择 MoveLines DuplicateLines DeleteLine",
            AllIconsKeys.Actions.ReformatCode,
            () => new MultiCaretPage()),
        new(
            "snippets",
            "代码片段与联动编辑",
            EditorGalleryCategory.Basics,
            "InsertSnippet Tabstop BeginLinkedEdit 占位符 镜像编辑",
            AllIconsKeys.Nodes.Template,
            () => new SnippetsPage()),
        new(
            "shared-document",
            "文档共享与分屏",
            EditorGalleryCategory.Basics,
            "EditorDocument EditorSession 分屏 同步编辑 多视图",
            AllIconsKeys.General.SplitHorizontally,
            () => new SharedDocumentPage()),

        new(
            "layout-options",
            "折行、空白与标尺",
            EditorGalleryCategory.Display,
            "EditorViewOptions WordWrap Whitespace ShowWhitespace ColumnRulers LineNumberMode",
            AllIconsKeys.General.Layout,
            () => new LayoutOptionsPage()),
        new(
            "folding-guides",
            "代码折叠与括号辅助",
            EditorGalleryCategory.Display,
            "FoldRegion FoldAll UnfoldAll IndentGuides RainbowBrackets 折叠 缩进线 括号匹配",
            AllIconsKeys.General.ShowAsTree,
            () => new FoldingAndGuidesPage()),
        new(
            "sticky-overview",
            "吸顶作用域与概览标尺",
            EditorGalleryCategory.Display,
            "EditorStickyHeader EditorOverviewRuler StickyScroll Minimap 概览标尺",
            AllIconsKeys.Actions.Preview,
            () => new StickyAndOverviewPage()),

        new(
            "search-replace",
            "查找与替换",
            EditorGalleryCategory.SearchAndDiff,
            "EditorSearchHeaderBar Search Replace Regex PreserveCase SearchInSelection",
            AllIconsKeys.General.Search,
            () => new SearchAndReplacePage()),
        new(
            "diff-editor",
            "差异对比视图",
            EditorGalleryCategory.SearchAndDiff,
            "DiffEditorView DiffSession SideBySide Inline IgnoreWhitespace Hunk Revert Accept",
            AllIconsKeys.General.SplitVertically,
            () => new DiffEditorPage()),

        new(
            "inlay-codelens",
            "内联提示与 CodeLens",
            EditorGalleryCategory.Decorations,
            "InlayHint CodeLens InlayHintInvoked CodeLensInvoked 参数提示",
            AllIconsKeys.CodeInsight.InlaySettings,
            () => new InlayAndCodeLensPage()),
        new(
            "ghost-text",
            "幽灵文本建议",
            EditorGalleryCategory.Decorations,
            "GhostText SetGhostText AcceptGhostText AcceptGhostTextWord AI 补全",
            AllIconsKeys.Actions.Lightning,
            () => new GhostTextPage()),
        new(
            "block-zones",
            "行间自定义区块",
            EditorGalleryCategory.Decorations,
            "BlockZone SetBlocks BlockPlacement BlockZoneTemplate 内联面板",
            AllIconsKeys.Nodes.Folder,
            () => new BlockZonesPage()),
        new(
            "diagnostics",
            "诊断与异步标注",
            EditorGalleryCategory.Decorations,
            "DiagnosticSpan SetDiagnosticLayer DocumentSnapshot Bind 波浪线 警告 错误",
            AllIconsKeys.General.WarningDialog,
            () => new DiagnosticsPage()),

        new(
            "completion-hover",
            "补全、悬停与签名",
            EditorGalleryCategory.IntelligenceAndExtensibility,
            "CompletionFeature HoverFeature SignatureHelpFeature 自动补全 参数提示",
            AllIconsKeys.CodeInsight.InlayGlobe,
            () => new CompletionAndHoverPage()),
        new(
            "actions-navigation",
            "快速修复、重命名与跳转",
            EditorGalleryCategory.IntelligenceAndExtensibility,
            "CodeActionFeature InlineRenameFeature NavigationFeature Outline 大纲",
            AllIconsKeys.Actions.Highlighting,
            () => new ActionsAndNavigationPage()),
        new(
            "extensibility",
            "Gutter、按键与浮层",
            EditorGalleryCategory.IntelligenceAndExtensibility,
            "IGutterLane IEditorInputHandler AnchoredOverlayHost ContextMenuCustomizer",
            AllIconsKeys.Nodes.Plugin,
            () => new ExtensibilityPage()),
        new(
            "collaboration",
            "协同编辑与大文件",
            EditorGalleryCategory.IntelligenceAndExtensibility,
            "CollaborativeBuffer PeerPresence 协同编辑 远端光标 大文件",
            AllIconsKeys.General.User,
            () => new CollaborationPage())
    ];
}
