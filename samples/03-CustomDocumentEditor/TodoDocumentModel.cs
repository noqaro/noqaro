using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Generator.Equals;
using Noqaro.Extensibility;
using R3;
using ZLinq;

namespace Noqaro.Samples.CustomDocumentEditor;

[Extension(
    "samples.todo-editor",
    L10n.Keys.ExtName,
    Description = L10n.Keys.ExtDescription,
    Publisher = "Noqaro Samples",
    License = "MIT",
    HomepageUrl = "https://noqaro.com/docs/sdk",
    Support = "https://github.com/noqaro/noqaro/issues",
    ReadmePath = "README.md")]
public sealed class TodoDocumentEditorExtension : NoqaroExtension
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
                    FilePatterns = ["*.noqtodo"],
                    Icon = IntellijIcons.General.ShowAsTree
                },
                commands => commands
                    .Add("undo", s => s.UndoCommand, new CommandOptions
                    {
                        Title = L10n.ActionUndo,
                        KeyBindings = ["Ctrl+Z"],
                        Icon = IntellijIcons.General.Undo
                    })
                    .Add("redo", s => s.RedoCommand, new CommandOptions
                    {
                        Title = L10n.ActionRedo,
                        KeyBindings = ["Ctrl+Y"],
                        Icon = IntellijIcons.General.Redo
                    })
                    .Add("clear-completed", s => s.ClearCompletedCommand, new CommandOptions
                    {
                        Title = L10n.ActionClearDone,
                        Icon = IntellijIcons.General.Delete
                    }))
            .AddEditor<TodoSummarySession, TodoSummaryView>("summary", new EditorOptions
            {
                DisplayName = L10n.EditorSummary,
                SupportsConcurrentEditors = true,
                FilePatterns = ["*.noqtodo"],
                Icon = IntellijIcons.General.EditorPreview
            });

        builder.AddContextualToolWindow<TodoBoardContextualViewModel, TodoBoardContextualView>("board", new ContextualToolWindowOptions
        {
            Title = L10n.EditorBoard,
            Icon = IntellijIcons.General.ShowAsTree,
            Order = 10
        });
    }
}

public sealed record TodoItem(string Text, bool Done);

[Equatable]
public sealed partial record TodoContent(
    [property: OrderedEquality] ImmutableArray<TodoItem> Items);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ImmutableArray<TodoItem>))]
internal sealed partial class TodoJsonContext : JsonSerializerContext;

public sealed class TodoDocumentFormat : IDocumentFormat<TodoContent>
{
    public async Task<DocumentReadResult<TodoContent>> ReadAsync(
        ResourceUri resource,
        Stream input,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (input.CanSeek && input.Length == 0)
            return new DocumentRead<TodoContent>(new TodoContent([]));

        try
        {
            var items = await JsonSerializer.DeserializeAsync(
                input,
                TodoJsonContext.Default.ImmutableArrayTodoItem,
                cancellationToken).ConfigureAwait(false);
            return new DocumentRead<TodoContent>(new TodoContent(items.IsDefault ? [] : items));
        }
        catch (JsonException ex)
        {
            return new DocumentReadRejected(
                new DocumentContentRejection(DocumentContentRejectionKind.InvalidContent, ex.Message));
        }
    }

    public async Task WriteAsync(
        TodoContent content,
        ResourceUri destination,
        Stream output,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await JsonSerializer.SerializeAsync(
            output,
            content.Items,
            TodoJsonContext.Default.ImmutableArrayTodoItem,
            cancellationToken).ConfigureAwait(false);
    }
}

public sealed class TodoDocument :
    IDocument<TodoContent>,
    ICreatableDocument<TodoContent>
{
    private readonly IDocumentContext<TodoContent> _context;
    private readonly ReactiveProperty<ContentVersion> _version;
    private readonly ReactiveProperty<ImmutableArray<TodoItem>> _items;
    private readonly ReactiveProperty<bool> _canUndo = new(false);
    private readonly ReactiveProperty<bool> _canRedo = new(false);
    private readonly Stack<(ImmutableArray<TodoItem> Items, ContentVersion Version)> _undo = [];
    private readonly Stack<(ImmutableArray<TodoItem> Items, ContentVersion Version)> _redo = [];

    public static TodoContent CreateInitialContent(ResourceUri resource) => new([]);

    public TodoDocument(IDocumentContext<TodoContent> context)
    {
        _context = context;
        _items = new ReactiveProperty<ImmutableArray<TodoItem>>(context.InitialContent.Items);
        _version = new ReactiveProperty<ContentVersion>(ContentVersion.Next());
    }

    public ReadOnlyReactiveProperty<ContentVersion> Version => _version;
    public ReadOnlyReactiveProperty<ImmutableArray<TodoItem>> Items => _items;
    public ReadOnlyReactiveProperty<bool> IsReadOnly => _context.IsReadOnly;
    public ReadOnlyReactiveProperty<bool> CanUndo => _canUndo;
    public ReadOnlyReactiveProperty<bool> CanRedo => _canRedo;

    public bool TryAdd(string text)
    {
        if (_context.IsReadOnly.CurrentValue || string.IsNullOrWhiteSpace(text))
            return false;

        Commit(_items.Value.Add(new TodoItem(text.Trim(), Done: false)));
        return true;
    }

    public bool TryToggle(int index)
    {
        var current = _items.Value;
        if (_context.IsReadOnly.CurrentValue || index < 0 || index >= current.Length)
            return false;

        Commit(current.SetItem(index, current[index] with { Done = !current[index].Done }));
        return true;
    }

    public bool TryClearCompleted()
    {
        var current = _items.Value;
        if (_context.IsReadOnly.CurrentValue || !current.AsValueEnumerable().Any(static i => i.Done))
            return false;

        var remaining = ImmutableCollectionsMarshal.AsImmutableArray(
            current.AsValueEnumerable().Where(static item => !item.Done).ToArray());
        Commit(remaining);
        return true;
    }

    public void Undo()
    {
        if (_context.IsReadOnly.CurrentValue || !_undo.TryPop(out var previous))
            return;

        _redo.Push((_items.Value, _version.Value));
        _items.Value = previous.Items;
        _version.Value = previous.Version;
        SyncHistoryFlags();
    }

    public void Redo()
    {
        if (_context.IsReadOnly.CurrentValue || !_redo.TryPop(out var next))
            return;

        _undo.Push((_items.Value, _version.Value));
        _items.Value = next.Items;
        _version.Value = next.Version;
        SyncHistoryFlags();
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

    private void Commit(ImmutableArray<TodoItem> nextItems)
    {
        _undo.Push((_items.Value, _version.Value));
        _redo.Clear();
        _items.Value = nextItems;
        _version.Value = ContentVersion.Next();
        SyncHistoryFlags();
    }

    private void SyncHistoryFlags()
    {
        _canUndo.Value = _undo.Count > 0;
        _canRedo.Value = _redo.Count > 0;
    }
}
