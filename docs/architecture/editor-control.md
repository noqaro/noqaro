# 编辑器控件（`Noqaro.Controls.Editor`）

`Noqaro.Controls.Editor` 构建在 `Noqaro.Text` 和 R3 之上，可以独立嵌入任意 Avalonia 12 应用。

## 会话与状态分层

| 类型 | 职责 |
| :--- | :--- |
| `BufferSession` | 共享缓冲区会话，持有底层文本快照（或 `CollaborativeBuffer`）与跨视图共享的 `DiagnosticInfo` 等缓冲区级元数据。 |
| `EditorSession` | 单视图会话，包装 `EditorState` 并通过纯函数 `EditorViewReducer` 维护当前视口的软换行、折叠展开态、选区、搜索状态（`SearchOptions`）与 Snippet Tabstop（`TabstopSession`）。同一 `BufferSession` 可挂接多个独立的 `EditorSession`。 |
| `AnnotationTree<TPayload>` | 基于区间索引的装饰树，承载 `StyleSpan`（语法与语义着色）、`DiagnosticSpan`、`FoldRegion`、`AnchoredInlineAdornment` 与 `AnchoredLineHighlight`，支持按可视字节区间枚举重叠项（`OverlappingEnumerator`）。 |

## 渲染、装订线与浮层

- `EditorView`（`TemplatedControl`）组合左侧 `EditorGutter`、主体 `EditorSurface`（实现 `ILogicalScrollable`，按可视行直接排版与绘制，不为每行创建 Avalonia 控件）、顶部 `EditorSearchHeaderBar` 以及 `AnchoredOverlayHost`。
- 装订线按车道扩展：`GutterLaneHost` 按序调度实现 `IGutterLane` 的车道（内置 `LineNumberGutterLane` 与 `FoldGutterLane`），每个车道独立参与测量、绘制与指针命中。
- `AnchoredOverlayHost` 将补全列表、悬停提示、签名帮助与内联重命名框锚定到逻辑文档坐标，滚动或文本编辑时自动跟随或销毁 `OverlayHandle`。
- `EditorTheme` 提供独立于宿主窗口主题的浅色/深色编辑器语法与界面令牌。

## 输入管线与语言特性

键盘和指针事件不写死在控件里，而是由 `EditorInputPipeline` 按 `EditorInputPriority` 依次分发给 `IEditorInputHandler`。没被特性拦截的按键才会落到 `KeyMap`，映射成 `EditorCommand`。

宿主接入时可以选用 `KeyMap.TextPrimitives`，只保留基础的光标与编辑原语，把查找、跳转、撤销/重做等高层快捷键统一交给工作台的命令作用域树来路由。

`EditorFeatureHost` 负责管理挂在当前视图上的 `IEditorFeature` 实例（多数同时实现 `IEditorInputHandler`），内置特性包括 `CompletionFeature`、`HoverFeature`、`SignatureHelpFeature`、`CodeActionFeature`、`InlineRenameFeature` 和 `NavigationFeature`。

## Tree-sitter 集成（`Noqaro.Controls.Editor.TreeSitter`）

- `TreeSitterRegistry` 与 `TreeSitterGrammar` 管理语言语法及查询（高亮 `highlights.scm`、折叠 `folds.scm`、大纲 `outline.scm`）。
- `TreeSitterService` 订阅文档增量变更，通过 `Rope.ReadChunkAt` 向 `TreeSitterParser` 提供零拷贝 UTF-8 分块输入，后台增量更新 `SyntaxTreeSnapshot`，并向 `EditorSession` 推送 `StyleSpan`、`FoldRegion` 以及供面包屑与大纲视图消费的符号树。
- `AstSelectionController` 基于当前 `SyntaxTreeSnapshot` 的 `SyntaxNodeInfo` 父链实现按语法节点逐级扩大或收缩选区。
- `TreeSitterCodeHighlighter` 实现 `Noqaro.Controls.Markdown` 的 `ICodeSyntaxHighlighter`，复用同一套语法定义渲染 Markdown 围栏代码块高亮。
