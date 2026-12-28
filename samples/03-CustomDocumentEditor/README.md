# 03 · Custom Document Editor

Custom live document (`*.noqtodo`) with background format reader/writer and concurrent board and summary editors.

## Demonstrated APIs

- `IDocumentFormat<TodoContent>` stateless background JSON reader/writer with source-generated `JsonSerializerContext`
- `IDocument<TodoContent>` + `ICreatableDocument<TodoContent>` with `IDocumentContext<TodoContent>.InitialContent` and `ContentVersion.Next()`
- Chained `builder.AddDocument<TodoDocument, TodoDocumentFormat, TodoContent>(...).AddEditor<TSession, TView>(...)`
- Dual concurrent `IEditorSession` views (`TodoBoardSession` / `TodoBoardView` + `TodoSummarySession` / `TodoSummaryView`) directly injecting `TodoDocument` for synchronous UI-thread R3 updates
- `IContextualToolWindow` observing `IEditors.Active` (`LocalActiveEditor { Document: TodoDocument }`) across both concurrent editors
