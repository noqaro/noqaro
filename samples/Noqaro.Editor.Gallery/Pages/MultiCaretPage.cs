using System.Collections.Immutable;
using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class MultiCaretPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;

    public MultiCaretPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "就绪");
        Disposables.Add(_telemetry);

        Button addNextBtn = EditorGalleryControls.ActionButton("选中下一匹配", "Ctrl+D", () =>
        {
            _session.Execute(SelectNextOccurrence.Instance);
            _editor.FocusSurface();
            _telemetry.ReportResult($"当前游标数：{_session.Current.Selections.Count}");
        });

        Button columnBoxBtn = EditorGalleryControls.ActionButton("演示列选择", "Alt+Drag", () =>
        {
            Rope text = _session.Current.Text;
            var ranges = ImmutableArray.CreateBuilder<SelectionRange>();
            for (int line = 4; line <= 7; line++)
            {
                ByteOffset s = text.ToByteOffset(new TextPosition(line, 15));
                ByteOffset e = text.ToByteOffset(new TextPosition(line, 24));
                ranges.Add(new SelectionRange(s, e));
            }
            _session.Execute(new SetSelections(SelectionSet.Canonicalize(ranges.ToImmutable().AsSpan(), ranges.Count - 1)));
            _editor.FocusSurface();
            _telemetry.ReportResult($"已创建 {_session.Current.Selections.Count} 行多游标");
        });

        Button moveUpBtn = EditorGalleryControls.ActionButton("上移行", "Alt+Up", () =>
        {
            _session.Execute(new MoveSelectedLines(VerticalDirection.Up));
            _editor.FocusSurface();
        });

        Button moveDownBtn = EditorGalleryControls.ActionButton("下移行", "Alt+Down", () =>
        {
            _session.Execute(new MoveSelectedLines(VerticalDirection.Down));
            _editor.FocusSurface();
        });

        Button dupLineBtn = EditorGalleryControls.ActionButton("复制行", "Ctrl+Shift+D", () =>
        {
            _session.Execute(new DuplicateLines(VerticalDirection.Down));
            _editor.FocusSurface();
        });

        Button delLineBtn = EditorGalleryControls.ActionButton("删除行", "Ctrl+Shift+K", () =>
        {
            _session.Execute(DeleteLines.Instance);
            _editor.FocusSurface();
        });

        Button resetBtn = EditorGalleryControls.ActionButton("重置文本", null, () =>
        {
            _session.Execute(SelectAllText.Instance);
            _session.Execute(new InsertText(Rope.FromChars(SampleCode)));
            _editor.FocusSurface();
            _telemetry.ReportResult("已重置");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(addNextBtn, columnBoxBtn, moveUpBtn, moveDownBtn, dupLineBtn, delLineBtn, resetBtn));

        InitializePage(
            "多游标与行操作",
            "基础编辑",
            "支持多光标批量编辑、矩形列选择，以及通过命令接口执行行移动、复制与删除。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private const string SampleCode = """
        public sealed class InventoryItem
        {
            public string Name { get; set; } = string.Empty;

            public int itemAlpha = 100;
            public int itemBeta  = 200;
            public int itemGamma = 300;
            public int itemDelta = 400;

            public int Total() => itemAlpha + itemBeta + itemGamma + itemDelta;
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        通过 `EditorSession.Execute(...)` 执行内置编辑命令：

        ```csharp
        // 选中下一个相同词并新增游标
        session.Execute(SelectNextOccurrence.Instance);

        // 向上 / 向下新增游标
        session.Execute(new AddCaretVertical(VerticalDirection.Down));

        // 常用行操作
        session.Execute(new MoveSelectedLines(VerticalDirection.Up));
        session.Execute(new MoveSelectedLines(VerticalDirection.Down));
        session.Execute(new DuplicateLines(VerticalDirection.Down));
        session.Execute(DeleteLines.Instance);
        ```

        ### 默认快捷键

        | 操作 | 快捷键 |
        | :--- | :--- |
        | 选中下一匹配 | `Ctrl+D` |
        | 矩形列选择 | `Alt` + 鼠标拖动 |
        | 上移 / 下移行 | `Alt+Up` / `Alt+Down` |
        | 复制 / 删除行 | `Ctrl+Shift+D` / `Ctrl+Shift+K` |
        """;
}
