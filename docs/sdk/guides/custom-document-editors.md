# 自定义文档编辑器

本节演示如何为自定义文件后缀（如 `*.noqtodo`）接入格式读写器、活文档与多视图编辑器。底层生命周期与冲突机制见 [Document 文档模型](../concepts/document-model.md)。

```mermaid
flowchart LR
    Stream["文件字节流"] <--> Format["IDocumentFormat&lt;TodoContent&gt;<br/>ReadAsync / WriteAsync"]
    Format -- "InitialContent" --> Doc["TodoDocument<br/>IDocument&lt;TodoContent&gt;"]
    Doc -- "ExportContent()" --> Format
    Doc <--> EdA["标签 A：TodoBoardSession"]
    Doc <--> EdB["标签 B：TodoSummarySession"]
```

## 1. 实现格式读写器 `IDocumentFormat<TContent>`

`IDocumentFormat<TContent>` 在后台线程完成字节流与快照载体 `TContent` 的转换：

```csharp
using System.Collections.Immutable;
using System.Text;
using Noqaro.Extensibility;

public sealed record TodoContent(ImmutableArray<string> Items);

public sealed class TodoDocumentFormat : IDocumentFormat<TodoContent>
{
    public async Task<DocumentReadResult<TodoContent>> ReadAsync(
        ResourceUri resource,
        Stream input,
        CancellationToken cancellationToken = default)
    {
        using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = await reader.ReadToEndAsync(cancellationToken);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new DocumentRead<TodoContent>(new TodoContent([.. lines]));
    }

    public async Task WriteAsync(
        TodoContent content,
        ResourceUri destination,
        Stream output,
        CancellationToken cancellationToken = default)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync(string.Join('\n', content.Items).AsMemory(), cancellationToken);
    }
}
```

## 2. 实现活文档 `IDocument<TContent>`

`TDocument` 在 UI 线程通过 `IDocumentContext<TContent>.InitialContent` 获取初始内容，按需叠加 `ICreatableDocument<TContent>`（支持 `Ctrl+N` 新建空白文档），并可在内部维护撤销历史供编辑器局部命令调用：

```csharp
using R3;

public sealed class TodoDocument :
    IDocument<TodoContent>,
    ICreatableDocument<TodoContent>
{
    private readonly IDocumentContext<TodoContent> _context;
    private readonly ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());
    private readonly ReactiveProperty<ImmutableArray<string>> _items;
    private readonly ReactiveProperty<bool> _canUndo = new(false);
    private readonly ReactiveProperty<bool> _canRedo = new(false);
    private readonly Stack<(ImmutableArray<string> Items, ContentVersion Version)> _undo = [];
    private readonly Stack<(ImmutableArray<string> Items, ContentVersion Version)> _redo = [];

    public static TodoContent CreateInitialContent(ResourceUri resource) => new([]);

    public TodoDocument(IDocumentContext<TodoContent> context)
    {
        _context = context;
        _items = new ReactiveProperty<ImmutableArray<string>>(context.InitialContent.Items);
    }

    public ReadOnlyReactiveProperty<ContentVersion> Version => _version;
    public ReadOnlyReactiveProperty<ImmutableArray<string>> Items => _items;
    public ReadOnlyReactiveProperty<bool> IsReadOnly => _context.IsReadOnly;
    public ReadOnlyReactiveProperty<bool> CanUndo => _canUndo;
    public ReadOnlyReactiveProperty<bool> CanRedo => _canRedo;

    public void Add(string text)
    {
        if (_context.IsReadOnly.CurrentValue || string.IsNullOrWhiteSpace(text))
            return;

        _undo.Push((_items.Value, _version.Value));
        _redo.Clear();
        _items.Value = _items.Value.Add(text.Trim());
        _version.Value = ContentVersion.Next();
        SyncHistory();
    }

    public void Undo()
    {
        if (_context.IsReadOnly.CurrentValue || !_undo.TryPop(out var prev))
            return;

        _redo.Push((_items.Value, _version.Value));
        _items.Value = prev.Items;
        _version.Value = prev.Version;
        SyncHistory();
    }

    public void Redo()
    {
        if (_context.IsReadOnly.CurrentValue || !_redo.TryPop(out var next))
            return;

        _undo.Push((_items.Value, _version.Value));
        _items.Value = next.Items;
        _version.Value = next.Version;
        SyncHistory();
    }

    TodoContent IDocument<TodoContent>.ExportContent() => new(_items.Value);

    ValueTask IAsyncDisposable.DisposeAsync()
    {
        _canUndo.Dispose();
        _canRedo.Dispose();
        _items.Dispose();
        _version.Dispose();
        return ValueTask.CompletedTask;
    }

    private void SyncHistory()
    {
        _canUndo.Value = _undo.Count > 0;
        _canRedo.Value = _redo.Count > 0;
    }
}
```

## 3. 实现编辑器会话 `IEditorSession`、局部命令与注册

每个打开的编辑器标签对应一个独立的 `IEditorSession` 实例，构造函数直接注入具体类型 `TodoDocument`（及可选的 `IEditorContext`）。通过 `CommunityToolkit.Mvvm` 的 `[RelayCommand]` 暴露编辑器专属操作（如撤销、重做），并在文档的 R3 状态变化时调用 `NotifyCanExecuteChanged()` 同步命令可用性：

```csharp
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;

public sealed partial class TodoBoardSession : IEditorSession
{
    private readonly CompositeDisposable _disposables = new();
    public TodoDocument Document { get; }
    public ImmutableArray<string> CurrentItems { get; private set; }

    public TodoBoardSession(TodoDocument document)
    {
        Document = document;
        CurrentItems = document.Items.CurrentValue;
        document.Items.Subscribe(items => CurrentItems = items).AddTo(_disposables);
        document.CanUndo.CombineLatest(document.IsReadOnly, static (_, _) => Unit.Default)
            .Skip(1).Subscribe(_ => UndoCommand.NotifyCanExecuteChanged()).AddTo(_disposables);
        document.CanRedo.CombineLatest(document.IsReadOnly, static (_, _) => Unit.Default)
            .Skip(1).Subscribe(_ => RedoCommand.NotifyCanExecuteChanged()).AddTo(_disposables);
    }

    public bool CanUndo => !Document.IsReadOnly.CurrentValue && Document.CanUndo.CurrentValue;
    public bool CanRedo => !Document.IsReadOnly.CurrentValue && Document.CanRedo.CurrentValue;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Document.Undo();

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Document.Redo();

    ValueTask IAsyncDisposable.DisposeAsync()
    {
        _disposables.Dispose();
        return ValueTask.CompletedTask;
    }
}

public sealed class TodoBoardView : UserControl;

public sealed class TodoEditorExtension : NoqaroExtension
{
    public override void Configure(IExtensionApplicationBuilder builder)
    {
        builder
            .AddDocument<TodoDocument, TodoDocumentFormat, TodoContent>("todo", new DocumentOptions
            {
                DisplayName = L10n.DocTodo
            })
            .AddEditor<TodoBoardSession, TodoBoardView>(
                "board",
                new EditorOptions
                {
                    DisplayName = L10n.EditorBoard,
                    SupportsConcurrentEditors = true,
                    FilePatterns = ["*.noqtodo"]
                },
                commands => commands
                    .Add("undo", s => s.UndoCommand, new CommandOptions
                    {
                        Title = L10n.CmdUndo,
                        KeyBindings = ["Ctrl+Z"]
                    })
                    .Add("redo", s => s.RedoCommand, new CommandOptions
                    {
                        Title = L10n.CmdRedo,
                        KeyBindings = ["Ctrl+Y", "Ctrl+Shift+Z"]
                    }));
    }
}
```

## 注意事项

1. 传给 `ReadAsync` 和 `WriteAsync` 的 `Stream` 由宿主创建和释放。套用 `StreamReader` / `StreamWriter` 时记得传 `leaveOpen: true`，方法返回后也不要再持有流引用。
2. 如果控件里有防抖或还没落进 `TDocument` 的暂存输入，实现 `IFlushEdits`（`FlushPendingEditsAsync()`）把它们刷进去。宿主在保存、重载和关闭检查前都会自动调用它。
3. 磁盘发生外部修改或用户手动重载时，如果想保留当前的 `TDocument` 实例和视图状态（比如选区、滚动位置），就实现 `IReloadableDocument<TContent>`；没实现时，宿主会在原标签槽位里建一个新实例替换掉旧的。
4. 需要从存储重新读取当前文档（比如切了解码参数后重新解析）时，调用 `IEditorContext.ReloadAsync()` 或 `IDocuments.ReloadAsync(documentId)`。
5. 上下文工具窗口或命令可以通过 `IEditors.Active` 模式匹配 `LocalActiveEditor { Document: TodoDocument doc, Session: ... }`，直接联动当前活跃文档。

完整示例：`samples/03-CustomDocumentEditor`。
