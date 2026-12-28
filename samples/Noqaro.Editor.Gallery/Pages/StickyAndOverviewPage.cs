using System.Collections.Immutable;
using System.Text;
using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class StickyAndOverviewPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;

    public StickyAndOverviewPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(BuildLongCode()));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        SeedDiagnostics();

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with
            {
                FontSize = 13.0,
                EnableStickyScroll = true,
                ShowOverviewRuler = true
            }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "向下滚动查看吸顶作用域与右侧概览标尺");
        Disposables.Add(_telemetry);

        var stickyCheck = new CheckBox { Content = "吸顶作用域头", IsChecked = true };
        stickyCheck.IsCheckedChanged += (_, _) =>
            _editor.Options = _editor.Options with { EnableStickyScroll = stickyCheck.IsChecked == true };

        var rulerCheck = new CheckBox { Content = "右侧概览标尺", IsChecked = true };
        rulerCheck.IsCheckedChanged += (_, _) =>
            _editor.Options = _editor.Options with { ShowOverviewRuler = rulerCheck.IsChecked == true };

        Button jumpMidBtn = EditorGalleryControls.ActionButton("跳到第 60 行", null, () =>
        {
            _editor.ScrollToLine(59);
            _telemetry.ReportResult("已滚动至第 60 行");
        });

        Button jumpTopBtn = EditorGalleryControls.ActionButton("回到顶部", null, () =>
        {
            _editor.ScrollToLine(0);
            _telemetry.ReportResult("已回到顶部");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(stickyCheck, rulerCheck, jumpMidBtn, jumpTopBtn));

        InitializePage(
            "吸顶作用域与概览标尺",
            "排版与导航",
            "滚动长文件时在顶部固定显示当前类与方法声明，并在右侧标尺中汇总诊断位置与可视范围。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private void SeedDiagnostics()
    {
        DocumentSnapshot snap = _session.Document.Current;
        Rope text = snap.Text;
        var builder = ImmutableArray.CreateBuilder<DiagnosticSpan>();
        for (int line = 12; line < text.LineCount; line += 22)
        {
            Interval<ByteOffset> span = text.GetLineSpan(line);
            if (!span.IsEmpty)
            {
                builder.Add(new DiagnosticSpan(
                    span,
                    line % 44 == 12 ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                    "Sample diagnostic"));
            }
        }
        _session.Document.SetDiagnosticLayer(LayerKey<DiagnosticSpan>.PrimaryDiagnostics, snap.Bind(builder.ToImmutable()));
    }

    private static string BuildLongCode()
    {
        var sb = new StringBuilder();
        sb.AppendLine("namespace Noqaro.Samples;");
        sb.AppendLine();
        sb.AppendLine("public sealed class WorkspaceIndexer");
        sb.AppendLine("{");
        for (int m = 1; m <= 6; m++)
        {
            sb.AppendLine($"    public int IndexPartition{m}(IReadOnlyList<string> paths)");
            sb.AppendLine("    {");
            sb.AppendLine("        int indexed = 0;");
            sb.AppendLine("        foreach (string path in paths)");
            sb.AppendLine("        {");
            for (int step = 1; step <= 8; step++)
                sb.AppendLine($"            if (path.Length > {step * 4}) indexed += {step};");
            sb.AppendLine("        }");
            sb.AppendLine("        return indexed;");
            sb.AppendLine("    }");
            sb.AppendLine();
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        editor.Options = EditorViewOptions.Default with
        {
            EnableStickyScroll = true,
            ShowOverviewRuler = true
        };
        ```

        - **吸顶作用域头**：点击顶部固定的声明行可直接跳回对应作用域起始行。
        - **右侧概览标尺**：点击或拖动标尺可快速定位到对应代码位置，并集中展示错误、警告与搜索命中标记。
        """;
}
