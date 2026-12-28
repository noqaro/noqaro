using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class ExtensibilityPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;
    private readonly HashSet<int> _breakpoints = [3, 6];
    private OverlayHandle? _activeOverlay;
    private bool _jkNavigationEnabled;

    public ExtensibilityPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 },
            ContextMenuCustomizer = BuildContextMenuItems
        };
        _telemetry = new EditorTelemetryStrip(_editor, "点击左侧红点泳道切换断点，或右键打开自定义菜单");
        Disposables.Add(_telemetry);

        _editor.GutterLanes.AddLane(new BreakpointLane(this));
        _editor.GutterLanes.AddLane(new DiffStripeLane());
        Disposables.Add(_editor.Inputs.Register(new ModalKeyHandler(this)));

        var jkCheck = new CheckBox { Content = "启用 j / k 上下移动拦截" };
        jkCheck.IsCheckedChanged += (_, _) =>
        {
            _jkNavigationEnabled = jkCheck.IsChecked == true;
            _editor.FocusSurface();
            _telemetry.ReportResult(_jkNavigationEnabled ? "按键拦截已开启：按 j/k 上下移动" : "已恢复正常文本输入");
        };

        Button overlayBtn = EditorGalleryControls.ActionButton("在光标处弹出浮层", null, ToggleAnchoredOverlay);

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(jkCheck, overlayBtn));

        InitializePage(
            "Gutter、按键与浮层",
            "代码智能与扩展",
            "展示自定义 Gutter 泳道（断点与修改状态条）、按键输入拦截、锚定浮层以及右键菜单扩展。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private IReadOnlyList<Control> BuildContextMenuItems(EditorContextMenuContext context)
    {
        int line = context.Session.Current.Text.ToPosition(context.Session.Current.Selections.Primary.Head).Line;
        var item = new MenuItem { Header = $"切换第 {line + 1} 行断点" };
        item.Click += (_, _) =>
        {
            ToggleBreakpoint(line);
            _editor.InvalidateVisual();
        };
        return [item];
    }

    private void ToggleBreakpoint(int line)
    {
        if (!_breakpoints.Remove(line))
            _breakpoints.Add(line);
        _telemetry.ReportResult($"第 {line + 1} 行断点已{(_breakpoints.Contains(line) ? "添加" : "移除")}");
    }

    private void ToggleAnchoredOverlay()
    {
        if (_activeOverlay is { IsOpen: true })
        {
            _activeOverlay.Close();
            _activeOverlay = null;
            _telemetry.ReportResult("已关闭浮层");
            return;
        }

        ByteOffset anchor = _session.Current.Selections.Primary.Head;
        var card = new PopupContainer
        {
            Padding = new Thickness(12, 8),
            Content = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = "锚定浮层示例", FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = "编辑上方文本时，浮层位置会自动跟随目标偏移移动。", Classes = { "small", "info" } }
                }
            }
        };

        _activeOverlay = _editor.Overlays.Show(card, new OffsetOverlayAnchor(anchor), new OverlayOptions(Placement: OverlayPlacement.BelowOrAbove));
        _telemetry.ReportResult("已打开锚定浮层（点击空白处或再次点击按钮关闭）");
    }

    public override void Dispose()
    {
        _activeOverlay?.Close();
        base.Dispose();
    }

    private sealed class BreakpointLane(ExtensibilityPage owner) : IGutterLane
    {
        private static readonly IBrush DotBrush = new SolidColorBrush(Color.Parse("#E05252"));

        public string Id => "gallery.breakpoints";
        public int Order => 10;
        public double MeasureWidth(in GutterLaneContext context) => 18.0;

        public void Render(DrawingContext drawingContext, Rect laneBounds, in GutterLaneContext context)
        {
            int lineCount = context.State.Text.LineCount;
            double lineHeight = context.LineHeight;
            for (int line = 0; line < lineCount; line++)
            {
                if (!owner._breakpoints.Contains(line))
                    continue;

                double topY = (line * lineHeight) - context.VerticalScrollOffset + 4.0;
                if (topY + lineHeight < 0 || topY > laneBounds.Height)
                    continue;

                var center = new Point(laneBounds.X + (laneBounds.Width * 0.5), topY + (lineHeight * 0.5));
                drawingContext.DrawEllipse(DotBrush, null, center, 4.5, 4.5);
            }
        }

        public bool OnPointerPressed(Point localPoint, Rect laneBounds, in GutterLaneContext context, EditorSession session)
        {
            int line = (int)Math.Floor((localPoint.Y + context.VerticalScrollOffset - 4.0) / context.LineHeight);
            if (line >= 0 && line < context.State.Text.LineCount)
            {
                owner.ToggleBreakpoint(line);
                return true;
            }
            return false;
        }
    }

    private sealed class DiffStripeLane : IGutterLane
    {
        private static readonly IBrush AddedBrush = new SolidColorBrush(Color.Parse("#4DA362"));
        private static readonly IBrush ModifiedBrush = new SolidColorBrush(Color.Parse("#4C8BF5"));

        public string Id => "gallery.diff";
        public int Order => 90;
        public double MeasureWidth(in GutterLaneContext context) => 4.0;

        public void Render(DrawingContext drawingContext, Rect laneBounds, in GutterLaneContext context)
        {
            int lineCount = context.State.Text.LineCount;
            double lineHeight = context.LineHeight;
            for (int line = 0; line < lineCount; line++)
            {
                IBrush? brush = line switch
                {
                    >= 3 and <= 5 => AddedBrush,
                    6 or 7 => ModifiedBrush,
                    _ => null
                };
                if (brush is null)
                    continue;

                double topY = (line * lineHeight) - context.VerticalScrollOffset + 4.0;
                if (topY + lineHeight < 0 || topY > laneBounds.Height)
                    continue;

                drawingContext.FillRectangle(brush, new Rect(laneBounds.X, topY, 3.0, Math.Max(1.0, lineHeight)));
            }
        }
    }

    private sealed class ModalKeyHandler(ExtensibilityPage owner) : IEditorInputHandler
    {
        public int Priority => 400;

        public bool OnTextInput(in EditorTextContext context)
        {
            if (!owner._jkNavigationEnabled)
                return false;

            if (context.Event.Text == "j")
            {
                context.Session.Execute(new MoveCaret(TextMotion.LineDown, Noqaro.Text.SelectionMode.Collapse));
                return true;
            }
            if (context.Event.Text == "k")
            {
                context.Session.Execute(new MoveCaret(TextMotion.LineUp, Noqaro.Text.SelectionMode.Collapse));
                return true;
            }
            return false;
        }
    }

    private const string SampleCode = """
        public sealed class PipelineRunner
        {
            public int Run(int count)
            {
                int total = 0;
                for (int i = 0; i < count; i++)
                    total += i;

                return total;
            }
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        // 1. 注册自定义 Gutter 泳道
        editor.GutterLanes.AddLane(new BreakpointLane());

        // 2. 注册按键/输入拦截器
        IDisposable inputReg = editor.Inputs.Register(new ModalKeyHandler());

        // 3. 在指定文本偏移处显示锚定浮层
        using OverlayHandle handle = editor.Overlays.Show(
            popupControl,
            new OffsetOverlayAnchor(caretOffset),
            new OverlayOptions(Placement: OverlayPlacement.BelowOrAbove));

        // 4. 追加自定义右键菜单项
        editor.ContextMenuCustomizer = ctx => [new MenuItem { Header = "自定义操作" }];
        ```
        """;
}
