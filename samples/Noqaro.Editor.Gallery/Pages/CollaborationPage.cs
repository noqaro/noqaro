using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Text;
using R3;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class CollaborationPage : EditorGalleryPageView
{
    private readonly EditorSession _aliceSession;
    private readonly EditorSession _bobSession;
    private readonly EditorView _aliceEditor;
    private readonly EditorView _bobEditor;
    private readonly Badge _collabStatus;
    private readonly List<CrdtOperation> _aliceQueue = [];
    private readonly List<CrdtOperation> _bobQueue = [];
    private bool _offline;
    private bool _syncing;

    private readonly EditorSession _largeSession;
    private readonly EditorView _largeEditor;
    private readonly Badge _largeStatus;

    public CollaborationPage()
    {
        Rope initial = Rope.FromChars(InitialCollabCode);
        _aliceSession = EditorSession.Create(new ReplicaId(1), initial);
        _bobSession = EditorSession.Create(new ReplicaId(2), initial);
        Disposables.Add(_aliceSession);
        Disposables.Add(_bobSession);
        Disposables.Add(new TreeSitterService(_aliceSession.Document, EditorGalleryControls.TryGrammar("csharp")));
        Disposables.Add(new TreeSitterService(_bobSession.Document, EditorGalleryControls.TryGrammar("csharp")));

        _aliceEditor = new EditorView { Session = _aliceSession, Options = EditorViewOptions.Default with { FontSize = 13.0 } };
        _bobEditor = new EditorView { Session = _bobSession, Options = EditorViewOptions.Default with { FontSize = 13.0 } };
        _collabStatus = new Badge { Classes = { "green-secondary" }, Text = "在线同步中" };

        Disposables.Add(_aliceSession.Document.Transitions.Subscribe(tr =>
        {
            if (tr.BroadcastOperations.Length > 0)
                ForwardOps(fromAlice: true, tr.BroadcastOperations);
        }));
        Disposables.Add(_bobSession.Document.Transitions.Subscribe(tr =>
        {
            if (tr.BroadcastOperations.Length > 0)
                ForwardOps(fromAlice: false, tr.BroadcastOperations);
        }));

        var offlineCheck = new CheckBox { Content = "模拟离线编辑" };
        offlineCheck.IsCheckedChanged += (_, _) =>
        {
            _offline = offlineCheck.IsChecked == true;
            _collabStatus.Text = _offline ? "已离线：两端可各自编辑，点击“合并变更”同步" : "在线同步中";
        };

        Button mergeBtn = EditorGalleryControls.ActionButton("合并离线变更", null, MergeOfflineQueues);

        Button presenceBtn = EditorGalleryControls.ActionButton("显示远端光标名牌", null, () =>
        {
            CollaborativeBuffer aliceBuf = _aliceSession.Document.Current.Buffer;
            CollaborativeBuffer bobBuf = _bobSession.Document.Current.Buffer;
            SelectionRange bobSel = _bobSession.Current.Selections.Primary;
            SelectionRange aliceSel = _aliceSession.Current.Selections.Primary;

            _aliceSession.Document.SetPeers([
                new PeerPresence(new ReplicaId(2), "Bob", Color.Parse("#3574F0"),
                    [new AnchoredSelection(aliceBuf.CreateAnchor(bobSel.Anchor, Affinity.Backward), aliceBuf.CreateAnchor(bobSel.Head, Affinity.Forward))])
            ]);
            _bobSession.Document.SetPeers([
                new PeerPresence(new ReplicaId(1), "Alice", Color.Parse("#3FB950"),
                    [new AnchoredSelection(bobBuf.CreateAnchor(aliceSel.Anchor, Affinity.Backward), bobBuf.CreateAnchor(aliceSel.Head, Affinity.Forward))])
            ]);
            _collabStatus.Text = "已更新远端光标与用户名牌";
        });

        var collabSplit = new SplitLayout
        {
            Orientation = Orientation.Horizontal,
            SplitFraction = 0.5,
            MinFirstSize = 200,
            MinSecondSize = 200,
            First = _aliceEditor,
            Second = _bobEditor
        };

        var collabPanel = new DockPanel
        {
            Children =
            {
                new Border
                {
                    [DockPanel.DockProperty] = Dock.Top,
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = EditorGalleryControls.SurfaceCard(EditorGalleryControls.WrapRow(offlineCheck, mergeBtn, presenceBtn, _collabStatus))
                },
                collabSplit
            }
        };

        _largeSession = EditorSession.Create(new ReplicaId(3), Rope.FromChars("// 点击上方按钮生成 50,000 行示例文档。\n"));
        Disposables.Add(_largeSession);
        _largeEditor = new EditorView
        {
            Session = _largeSession,
            Options = EditorViewOptions.Default with { FontSize = 13.0, WrapMode = EditorWrapMode.Off }
        };
        _largeStatus = new Badge { Classes = { "blue-secondary" }, Text = "当前 1 行" };

        Button generateBtn = EditorGalleryControls.ActionButton("加载 50,000 行文档", null, LoadLargeDocument);
        Button jumpBtn = EditorGalleryControls.ActionButton("跳至第 40,000 行", null, () =>
        {
            int target = Math.Min(39_999, _largeSession.Current.Text.LineCount - 1);
            _largeEditor.ScrollToLine(target);
            _largeStatus.Text = $"已滚动至第 {target + 1:N0} 行";
        });

        var largePanel = new DockPanel
        {
            Children =
            {
                new Border
                {
                    [DockPanel.DockProperty] = Dock.Top,
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = EditorGalleryControls.SurfaceCard(EditorGalleryControls.WrapRow(generateBtn, jumpBtn, _largeStatus))
                },
                _largeEditor
            }
        };

        var tabs = new TabControl
        {
            Items =
            {
                new TabItem { Header = "双端协同编辑", Content = collabPanel },
                new TabItem { Header = "大文件浏览（50,000 行）", Content = largePanel }
            }
        };

        InitializePage(
            "协同编辑与大文件",
            "代码智能与扩展",
            "支持多端实时同步、离线编辑合并与远端协作者光标名牌，并可流畅浏览与检索数万行大型文本文件。",
            controlsCard: null,
            editorHost: tabs,
            footerStrip: null,
            DocsMarkdown,
            splitFraction: 0.64);
    }

    private void ForwardOps(bool fromAlice, IReadOnlyList<CrdtOperation> ops)
    {
        if (_syncing)
            return;

        if (_offline)
        {
            (fromAlice ? _aliceQueue : _bobQueue).AddRange(ops);
            _collabStatus.Text = $"离线待合并：Alice {_aliceQueue.Count} 条 / Bob {_bobQueue.Count} 条";
            return;
        }

        _syncing = true;
        try
        {
            (fromAlice ? _bobSession : _aliceSession).Document.IntegrateRemote([.. ops]);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void MergeOfflineQueues()
    {
        _syncing = true;
        try
        {
            if (_aliceQueue.Count > 0)
            {
                _bobSession.Document.IntegrateRemote([.. _aliceQueue]);
                _aliceQueue.Clear();
            }
            if (_bobQueue.Count > 0)
            {
                _aliceSession.Document.IntegrateRemote([.. _bobQueue]);
                _bobQueue.Clear();
            }
        }
        finally
        {
            _syncing = false;
        }

        bool converged = _aliceSession.Current.Text.ToString() == _bobSession.Current.Text.ToString();
        _collabStatus.Text = converged ? "合并完成：两端内容完全一致" : "合并状态异常";
    }

    private void LoadLargeDocument()
    {
        var sw = Stopwatch.StartNew();
        var sb = new StringBuilder(50_000 * 48);
        for (int i = 1; i <= 50_000; i++)
            sb.Append($"// Line {i:D5}: sample log entry status=OK payload=0x{i:X6}\n");

        Rope rope = Rope.FromChars(sb.ToString());
        _largeSession.Execute(SelectAllText.Instance);
        _largeSession.Execute(new InsertText(rope));
        sw.Stop();
        _largeStatus.Text = $"已加载 {rope.LineCount:N0} 行（{rope.ByteLength.Value / 1024.0:F0} KB），耗时 {sw.ElapsedMilliseconds} ms";
    }

    private const string InitialCollabCode = """
        public sealed class SharedNotes
        {
            public string Title { get; set; } = "Sprint Plan";
            public int Version { get; set; } = 1;
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        #### 协同编辑与远端光标

        ```csharp
        // 订阅本地变更并同步到对端
        sessionA.Document.Transitions.Subscribe(tr =>
        {
            if (tr.BroadcastOperations.Length > 0)
                sessionB.Document.IntegrateRemote(tr.BroadcastOperations.AsSpan());
        });

        // 显示远端协作者光标与名牌
        sessionA.Document.SetPeers([
            new PeerPresence(
                new ReplicaId(2),
                DisplayName: "Bob",
                AccentColor: Color.Parse("#3574F0"),
                Selections: remoteAnchoredSelections)
        ]);
        ```
        """;
}
