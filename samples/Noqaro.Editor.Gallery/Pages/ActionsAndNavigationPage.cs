using System.Collections.Immutable;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using Noqaro.Text;
using R3;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class ActionsAndNavigationPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;
    private readonly CodeActionFeature _codeActions;
    private readonly InlineRenameFeature _rename;
    private readonly TreeView _outlineTree;

    public ActionsAndNavigationPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        var syntaxService = new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp"));
        Disposables.Add(syntaxService);

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "按 Ctrl+. 快速修复，F2 重命名，Ctrl+Click 跳转定义");
        Disposables.Add(_telemetry);

        _codeActions = new CodeActionFeature(new DemoCodeActionSource());
        _rename = new InlineRenameFeature(new DemoRenameSource());
        var navigation = new NavigationFeature(new DemoNavigationSource());

        _editor.InstallFeature(_codeActions);
        _editor.InstallFeature(_rename);
        _editor.InstallFeature(navigation);

        Button quickFixBtn = EditorGalleryControls.ActionButton("快速修复", "Ctrl+.", () =>
        {
            _editor.FocusSurface();
            _codeActions.Trigger();
            _telemetry.ReportResult("已打开快速修复菜单");
        });

        Button renameBtn = EditorGalleryControls.ActionButton("重命名符号", "F2", () =>
        {
            Rope text = _session.Current.Text;
            if (text.TryFindNext("Calculate"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> hit))
            {
                _session.Execute(new SetSelections(SelectionSet.Caret(hit.Start)));
                _editor.FocusSurface();
                _rename.StartRename();
                _telemetry.ReportResult("已进入行内重命名");
            }
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(quickFixBtn, renameBtn));

        _outlineTree = new TreeView { Padding = new Thickness(6) };
        _outlineTree.SelectionChanged += (_, _) =>
        {
            if (_outlineTree.SelectedItem is TreeViewItem { Tag: SyntaxSymbolNode node })
            {
                _session.Execute(new SetSelections(SelectionSet.Caret(node.SelectionSpan.Start)));
                _editor.ScrollToLine(_session.Current.Text.ToPosition(node.SelectionSpan.Start).Line);
                _editor.FocusSurface();
                _telemetry.ReportResult($"已跳转到符号：{node.Name}");
            }
        };

        Disposables.Add(syntaxService.Outline.Subscribe(UpdateOutline));

        var editorWithOutline = new SplitLayout
        {
            Orientation = Orientation.Horizontal,
            SplitFraction = 0.72,
            MinFirstSize = 260,
            MinSecondSize = 150,
            First = _editor,
            Second = new DockPanel
            {
                Children =
                {
                    new Border
                    {
                        [DockPanel.DockProperty] = Dock.Top,
                        Padding = new Thickness(12, 8),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding(),
                        Child = new TextBlock { Text = "符号大纲", Classes = { "small", "info" } }
                    },
                    _outlineTree
                }
            }
        };

        InitializePage(
            "快速修复、重命名与跳转",
            "代码智能与扩展",
            "提供快速修复（CodeActionFeature）、行内符号重命名（InlineRenameFeature）、Ctrl+Click 跳转定义与符号大纲联动。",
            controlsCard,
            editorWithOutline,
            _telemetry,
            DocsMarkdown,
            splitFraction: 0.62);
    }

    private void UpdateOutline(ImmutableArray<SyntaxSymbolNode> roots)
    {
        _outlineTree.Items.Clear();
        foreach (SyntaxSymbolNode sym in roots)
            _outlineTree.Items.Add(BuildOutlineNode(sym));
    }

    private static TreeViewItem BuildOutlineNode(SyntaxSymbolNode node)
    {
        IconKey icon = node.Kind switch
        {
            SyntaxSymbolKind.Class => AllIconsKeys.Nodes.Class,
            SyntaxSymbolKind.Interface => AllIconsKeys.Nodes.Interface,
            SyntaxSymbolKind.Method => AllIconsKeys.Nodes.Method,
            SyntaxSymbolKind.Property => AllIconsKeys.Nodes.Property,
            _ => AllIconsKeys.Nodes.Field
        };

        var item = new TreeViewItem
        {
            Tag = node,
            IsExpanded = true,
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Icon { Key = icon, IconSize = 14 },
                    new TextBlock { Text = node.Name, Classes = { "small" } }
                }
            }
        };
        foreach (SyntaxSymbolNode child in node.Children)
            item.Items.Add(BuildOutlineNode(child));
        return item;
    }

    private sealed class DemoCodeActionSource : ICodeActionSource
    {
        public Task<ImmutableArray<CodeActionItem>> ProvideCodeActionsAsync(
            DocumentSnapshot document,
            Interval<ByteOffset> selectionSpan,
            ImmutableArray<DiagnosticSpan> overlappingDiagnostics,
            CancellationToken cancellationToken = default)
        {
            var actions = ImmutableArray.CreateBuilder<CodeActionItem>();
            if (document.Text.TryFindNext("var total"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> span))
            {
                actions.Add(new CodeActionItem(
                    "将 var 替换为显式类型 int",
                    CodeActionKind.Refactor,
                    [new CodeActionEdit(new Interval<ByteOffset>(span.Start, span.Start + 3), "int")],
                    IsPreferred: true));
            }
            return Task.FromResult(actions.ToImmutable());
        }
    }

    private sealed class DemoRenameSource : IInlineRenameSource
    {
        public Task<RenameTarget> PrepareRenameAsync(DocumentSnapshot document, ByteOffset caretOffset, CancellationToken cancellationToken = default)
        {
            Interval<ByteOffset> word = TextSegmentation.WordAt(document.Text, caretOffset);
            return Task.FromResult<RenameTarget>(word.IsEmpty
                ? new CannotRename("请将光标置于标识符上")
                : new RenamePrepared(word, document.Text.DecodeSlice(word)));
        }

        public Task<RenamePlan> ComputeRenameAsync(DocumentSnapshot document, ByteOffset symbolOffset, string newName, CancellationToken cancellationToken = default)
        {
            Rope text = document.Text;
            Interval<ByteOffset> word = TextSegmentation.WordAt(text, symbolOffset);
            if (word.IsEmpty)
                return Task.FromResult<RenamePlan>(new RenameRejected("未选中有效标识符"));

            byte[] needle = Encoding.UTF8.GetBytes(text.DecodeSlice(word));
            var edits = ImmutableArray.CreateBuilder<CodeActionEdit>();
            ByteOffset cursor = ByteOffset.Zero;
            while (text.TryFindNext(needle, cursor, wrapAround: false, out Interval<ByteOffset> hit))
            {
                edits.Add(new CodeActionEdit(hit, newName));
                cursor = hit.End;
            }
            return Task.FromResult<RenamePlan>(new RenameEdits(edits.ToImmutable()));
        }
    }

    private sealed class DemoNavigationSource : INavigationSource
    {
        public Task<NavigationLinkResult> ProbeLinkAsync(DocumentSnapshot document, ByteOffset offset, CancellationToken cancellationToken = default)
        {
            Interval<ByteOffset> word = TextSegmentation.WordAt(document.Text, offset);
            return Task.FromResult<NavigationLinkResult>(!word.IsEmpty && document.Text.DecodeSlice(word) == "Calculate"
                ? new NavigationLinkFound(word)
                : NavigationLinkResult.None);
        }

        public Task<NavigationDestination> ResolveDefinitionAsync(DocumentSnapshot document, ByteOffset offset, CancellationToken cancellationToken = default)
        {
            Interval<ByteOffset> word = TextSegmentation.WordAt(document.Text, offset);
            if (!word.IsEmpty && document.Text.DecodeSlice(word) == "Calculate" &&
                document.Text.TryFindNext("private static int Calculate"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> def))
            {
                ByteOffset target = def.Start + 19;
                return Task.FromResult<NavigationDestination>(new SameDocumentDestination(target, new Interval<ByteOffset>(target, def.End)));
            }
            return Task.FromResult(NavigationDestination.None);
        }
    }

    private const string SampleCode = """
        public sealed class PricingService
        {
            public int Evaluate(int unitPrice, int quantity)
            {
                var total = Calculate(unitPrice, quantity);
                return total;
            }

            private static int Calculate(int a, int b) => a * b;
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        editor.InstallFeature(new CodeActionFeature(codeActionSource));
        editor.InstallFeature(new InlineRenameFeature(renameSource));
        editor.InstallFeature(new NavigationFeature(navigationSource));
        ```

        ### 快捷键

        | 功能 | 快捷键 |
        | :--- | :--- |
        | 快速修复 | `Ctrl+.` |
        | 行内重命名 | `F2` |
        | 跳转定义 | `Ctrl+Click` / `F12` |
        """;
}
