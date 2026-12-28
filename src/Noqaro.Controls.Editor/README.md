# Noqaro.Controls.Editor

Modern, extensible Avalonia 12 code editor control built on `Noqaro.Text` (`Rope` + Fugue P2P CRDT), `Noqaro.Jewel`, and R3.

## Quick Start

```csharp
using Noqaro.Controls.Editor;
using Noqaro.Controls.Editor.Features;
using Noqaro.Text;

var session = EditorSession.Create(new ReplicaId(1), Rope.FromChars("Console.WriteLine(\"Hello\");"));
var editor = new EditorView { Session = session };

// Opt into modular IDE features built on public core primitives
var completion = editor.Features.Use(new CompletionFeature());
var hover      = editor.Features.Use(new HoverFeature());
var signature  = editor.Features.Use(new SignatureHelpFeature());
var actions    = editor.Features.Use(new CodeActionFeature());
var nav        = editor.Features.Use(new NavigationFeature());
var rename     = editor.Features.Use(new InlineRenameFeature());
```

## Core Primitives

- **Document & Collaboration (`BufferSession`, `EditorSession`, `PeerPresence`)**: Pure `(EditorViewState, EditorIntent) -> EditorViewTransition` reducer (`EditorDispatchResult`) with Fugue CRDT sync, split-view shared buffers, and remote peer cursor/selection badges.
- **Diff & Merge (`DiffSession`, `DiffEditorView`)**: Dual-pane (`DiffViewMode.SideBySide`) pixel-locked scroll sync with `DiffAlignmentGap` diagonal shading, unified (`DiffViewMode.Inline`) zero-control deleted-line canvas zones, intra-hunk word highlights, and undoable hunk revert/accept actions.
- **Viewport Chrome & Decorations**: Top-overlay `EditorStickyHeader`, pre-bucketed `EditorOverviewRuler`, rainbow bracket pair colorization, active indent guide, column `Rulers`, priority-layered `StyleSpan` (`StylePayload`), `DiagnosticSpan` (`DiagnosticPayload`), zero-control `CodeLens` (`CodeLensClicked`), interactive `InlayHint` (`InlayHintClicked`), multi-line `GhostText` (`AcceptGhostText` / `AcceptNextGhostWord`), auto-measured `BlockZone`, `FoldRegion` (`FoldPayload`), and pluggable `IGutterLane` (`EditorView.GutterLanes`).
- **Input Pipeline (`EditorView.Input`)**: Priority-ordered `IEditorInputHandler` interception for keys, text commits, clicks, and debounced hover.
- **Anchored Overlay Host (`EditorView.Overlays`)**: Window-level `OverlayLayer` anchoring to carets, document offsets, or sibling overlays with automatic edge flipping and pointer-exit grace timers.
- **Tabstop & Linked-Edit Engine (`EditorSession.InsertSnippet` / `BeginLinkedEdit`)**: CRDT-anchored multi-span editing powering snippets, inline rename, and linked tags.

## Further Reading

- [Editor Control Architecture](../../docs/architecture/editor-control.md)
- [Text Engine Architecture](../../docs/architecture/text-engine.md)
