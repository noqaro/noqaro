# Noqaro.Controls.Editor.TreeSitter

Zero-copy UTF-8 incremental Tree-sitter syntax, folding, outline symbol, and AST structural selection engine for `Noqaro.Text` and `Noqaro.Controls.Editor`.

- **`TreeSitterRegistry` & `TreeSitterGrammar`**: Language-agnostic registry with lazy native library loading, caching, alias/extension lookup (`TryGetByLanguageId` / `TryGetByFilePath`), embedded `.scm` queries (`highlights.scm`, `folds.scm`, `outline.scm`), plugin directory discovery (`RegisterDirectory`), and grammar-shared lazily compiled read-only `TSQuery` handles.
- **`TreeSitterParser` & `TreeSitterService`**: Zero-copy `TSInput` over `Rope` UTF-8 chunks, `ts_tree_edit` incremental re-parsing, typed `Channel` background actor with `ChangeSet.Compose` coalescing, viewport-scoped highlight queries (`BindViewport` / `SetVisibleLineRange`) keeping large-file updates `O(viewport)`, and outline symbol extraction for breadcrumbs and outline views.
- **`AstSelectionController`**: AST-guided structural selection expand/shrink.
- **`TreeSitterCodeHighlighter`**: Pooled-parser `ICodeSyntaxHighlighter` bridge for `Noqaro.Controls.Markdown` and `Noqaro.Jewel`'s `CodeBlock` (implements `IDisposable` to release pooled native parsers).
