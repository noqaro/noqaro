using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using R3;
using ZLinq;

namespace Noqaro.Samples.CustomDocumentEditor;

public sealed partial class TodoBoardContextualViewModel : ObservableObject, IContextualToolWindow, IDisposable
{
    private readonly IEditors _editors;
    private readonly CompositeDisposable _disposables = new();
    private readonly ReadOnlyReactiveProperty<bool> _isAvailable;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string DraftText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearCompletedCommand))]
    public partial bool CanEdit { get; private set; }

    public TodoBoardContextualViewModel(IContextualToolWindowContext context, IEditors editors)
    {
        _editors = editors;

        _isAvailable = editors.Active
            .Select(static active => active.Value is LocalActiveEditor { Document: TodoDocument })
            .ToReadOnlyReactiveProperty(editors.Active.CurrentValue.Value is LocalActiveEditor { Document: TodoDocument })
            .AddTo(_disposables);

        context.Chrome.SetActions(
            ToolWindowAction.Command(L10n.ActionClearDone, ClearCompletedCommand, IntellijIcons.General.Delete));

        var writableSub = new SerialDisposable().AddTo(_disposables);
        editors.Active.Subscribe(active =>
        {
            if (active.Value is LocalActiveEditor { Document: TodoDocument document })
            {
                CanEdit = !document.IsReadOnly.CurrentValue;
                writableSub.Disposable = document.IsReadOnly.Subscribe(ro => CanEdit = !ro);
            }
            else
            {
                writableSub.Disposable = null;
                CanEdit = false;
            }
        }).AddTo(_disposables);
    }

    public ReadOnlyReactiveProperty<bool> IsAvailable => _isAvailable;

    private bool CanAdd() => CanEdit && !string.IsNullOrWhiteSpace(DraftText);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var text = DraftText.Trim();
        if (text.Length == 0)
            return;

        if (_editors.Active.CurrentValue.Value is LocalActiveEditor { Document: TodoDocument document } &&
            document.TryAdd(text))
        {
            DraftText = string.Empty;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void ClearCompleted()
    {
        if (_editors.Active.CurrentValue.Value is LocalActiveEditor { Document: TodoDocument document })
            document.TryClearCompleted();
    }

    public void Dispose() => _disposables.Dispose();
}

public sealed record TodoRow(int Index, string Text, bool Done, bool IsReadOnly)
{
    public bool IsEditable => !IsReadOnly;
}

public sealed partial class TodoBoardSession : ObservableObject, IEditorSession
{
    private readonly TodoDocument _document;
    private readonly CompositeDisposable _disposables = new();

    public ObservableCollection<TodoRow> Rows { get; } = [];

    public TodoBoardSession(TodoDocument document)
    {
        _document = document;
        document.Items
            .CombineLatest(document.IsReadOnly, static (items, ro) => (items, ro))
            .Subscribe(state =>
            {
                SyncRows(state.items, state.ro);
                ClearCompletedCommand.NotifyCanExecuteChanged();
                UndoCommand.NotifyCanExecuteChanged();
                RedoCommand.NotifyCanExecuteChanged();
            })
            .AddTo(_disposables);
        document.CanUndo.Skip(1).Subscribe(_ => UndoCommand.NotifyCanExecuteChanged()).AddTo(_disposables);
        document.CanRedo.Skip(1).Subscribe(_ => RedoCommand.NotifyCanExecuteChanged()).AddTo(_disposables);
    }

    public bool CanUndo => !_document.IsReadOnly.CurrentValue && _document.CanUndo.CurrentValue;
    public bool CanRedo => !_document.IsReadOnly.CurrentValue && _document.CanRedo.CurrentValue;

    public bool CanClearCompleted =>
        !_document.IsReadOnly.CurrentValue &&
        _document.Items.CurrentValue.AsValueEnumerable().Any(static i => i.Done);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => _document.Undo();

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => _document.Redo();

    [RelayCommand(CanExecute = nameof(CanClearCompleted))]
    private void ClearCompleted() => _document.TryClearCompleted();

    [RelayCommand]
    private void Toggle(int index) => _document.TryToggle(index);

    ValueTask IAsyncDisposable.DisposeAsync()
    {
        _disposables.Dispose();
        return ValueTask.CompletedTask;
    }

    private void SyncRows(ImmutableArray<TodoItem> items, bool readOnly)
    {
        for (var i = 0; i < items.Length; i++)
        {
            var nextRow = new TodoRow(i, items[i].Text, items[i].Done, readOnly);
            if (i < Rows.Count)
            {
                if (Rows[i] != nextRow)
                    Rows[i] = nextRow;
            }
            else
            {
                Rows.Add(nextRow);
            }
        }

        while (Rows.Count > items.Length)
            Rows.RemoveAt(Rows.Count - 1);
    }
}

public sealed partial class TodoSummarySession : ObservableObject, IEditorSession
{
    private readonly TodoDocument _document;
    private readonly ILocalization _loc;
    private readonly CompositeDisposable _disposables = new();

    [ObservableProperty]
    public partial string TotalText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CompletedText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string RemainingText { get; private set; } = string.Empty;

    public TodoSummarySession(TodoDocument document, ILocalization loc)
    {
        _document = document;
        _loc = loc;

        document.Items.Subscribe(Render).AddTo(_disposables);
        loc.Culture.Skip(1).Subscribe(_ => Render(_document.Items.CurrentValue)).AddTo(_disposables);
    }

    ValueTask IAsyncDisposable.DisposeAsync()
    {
        _disposables.Dispose();
        return ValueTask.CompletedTask;
    }

    private void Render(ImmutableArray<TodoItem> items)
    {
        var completed = items.AsValueEnumerable().Count(static item => item.Done);
        TotalText = _loc.SummaryTotal(items.Length);
        CompletedText = _loc.SummaryCompleted(completed);
        RemainingText = _loc.SummaryRemaining(items.Length - completed);
    }
}
