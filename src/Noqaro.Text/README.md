# Noqaro.Text

Immutable, zero-UI UTF-8 text engine for .NET:

- **`SumTree<TItem, TSummary>`**: Persistent B+Tree parameterized by monoidal summaries and monotonic dimension projections.
- **`Rope`**: Immutable UTF-8 sequence with `O(1)` snapshots, `O(1)` rolling hash, and `O(log N)` conversions across UTF-8 bytes, UTF-16 code units, and 2D `(Line, Column)` coordinates.
- **`ChangeSet`**: Associative, invertible text transformations (`C^-1 ∘ C = id`).
- **`CollaborativeBuffer`**: Run-length compressed Fugue sequence CRDT with causal out-of-order buffering, serializable logical anchors (`Anchor`, `AnchoredInterval`, `AnchoredSelection`), and per-replica selective undo/redo (`BufferEditResult`).
- **`TextDiff`**: Patience unique-line anchor alignment + intra-hunk word-level LCS diff (`TextDiffResult`, `CreateRevertHunkChangeSet`, `CreateAcceptHunkChangeSet`).
- **`EditorState` & `EditorReducer`**: Pure headless multi-caret editing state machine (`EditorCommandResult`) with language-aware `TextEditingOptions` (auto-pairs, smart 3-line enter, line move/duplicate/delete/join), soft-wrap/fold-aware visual line stepping, and CRDT-anchored atomic replacements.
