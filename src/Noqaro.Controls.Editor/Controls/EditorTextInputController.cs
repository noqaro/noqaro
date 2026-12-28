using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

internal sealed class EditorTextInputController(EditorSurface surface)
{
    private string? _lastWholeLineClipboardPayload;

    public bool OnKeyDown(KeyEventArgs e)
    {
        EditorSession session = surface.Session;

        if (surface.OwnerView is { } ownerView)
        {
            var keyCtx = new EditorKeyContext(ownerView, session, e);
            if (ownerView.Inputs.DispatchKeyDown(in keyCtx))
            {
                e.Handled = true;
                return true;
            }
        }

        EditorSessionState state = session.Current;
        KeyModifiers mods = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);

        if (e.Key == Key.Tab && mods == KeyModifiers.None)
        {
            if (!state.IsReadOnly && state.GhostText.IsActive)
            {
                session.AcceptGhostText();
                e.Handled = true;
                return true;
            }

            if (state.Tabstops.IsActive)
            {
                session.StepTabstop(1);
                e.Handled = true;
                return true;
            }
        }
        else if (e.Key == Key.Tab && mods == KeyModifiers.Shift && state.Tabstops.IsActive)
        {
            session.StepTabstop(-1);
            e.Handled = true;
            return true;
        }
        else if (e.Key == Key.Right && mods == KeyModifiers.Control && !state.IsReadOnly && state.GhostText.IsActive)
        {
            session.AcceptNextGhostWord();
            e.Handled = true;
            return true;
        }

        KeyMap keyMap = surface.OwnerView?.KeyMap ?? KeyMap.Default;
        KeyBindingResult binding = keyMap.Resolve(e.Key, mods);

        switch (binding.Value)
        {
            case KeyIgnored:
                return false;

            case KeyExecuteCommand(var rawCommand):
            {
                EditorCommand resolvedCommand = AdaptViewportMotion(rawCommand);
                session.Execute(resolvedCommand, surface.DisplayNavigator);
                e.Handled = true;
                return true;
            }

            case KeyOpenSearch(var expandReplace):
                session.OpenSearch(expandReplace);
                e.Handled = true;
                return true;

            case KeyEscape:
                session.Escape();
                e.Handled = true;
                return true;

            case KeyToggleFold:
            {
                int caretLine = state.Text.ToPosition(state.Selections.Primary.Head).Line;
                session.ToggleFoldAtLine(caretLine);
                e.Handled = true;
                return true;
            }

            case KeyFoldAll:
                session.FoldAll();
                e.Handled = true;
                return true;

            case KeyUnfoldAll:
                session.UnfoldAll();
                e.Handled = true;
                return true;

            case KeyCopy:
                _ = CopyToClipboardAsync();
                e.Handled = true;
                return true;

            case KeyCut:
                _ = CutToClipboardAsync();
                e.Handled = true;
                return true;

            case KeyPaste:
                _ = PasteFromClipboardAsync();
                e.Handled = true;
                return true;

            default:
                return false;
        }
    }

    public bool OnTextInput(TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
            return false;

        if (surface.OwnerView is { } ownerView)
        {
            var textCtx = new EditorTextContext(ownerView, surface.Session, e);
            if (ownerView.Inputs.DispatchTextInput(in textCtx))
            {
                e.Handled = true;
                return true;
            }
        }

        string cleaned = StripNonPrintableControlChars(e.Text);
        if (cleaned.Length == 0)
            return false;

        Rope inserted = Rope.FromChars(cleaned);
        EditorCommand cmd = surface.Session.Current.Composition.IsActive
            ? new CommitComposition(inserted)
            : new InsertText(inserted);

        surface.Session.Execute(cmd, surface.DisplayNavigator);
        e.Handled = true;
        return true;
    }

    public async Task CopyToClipboardAsync()
    {
        if (TopLevel.GetTopLevel(surface)?.Clipboard is not { } clipboard)
            return;

        string payload = ExtractClipboardPayload(surface.Session.Current, out bool isWholeLine);
        if (payload.Length == 0)
            return;

        _lastWholeLineClipboardPayload = isWholeLine ? payload : null;
        await clipboard.SetTextAsync(payload);
    }

    public async Task CutToClipboardAsync()
    {
        EditorSession session = surface.Session;
        EditorSessionState state = session.Current;
        if (state.IsReadOnly)
            return;

        string payload = ExtractClipboardPayload(state, out bool isWholeLine);
        session.Execute(CutLineOrSelection.Instance, surface.DisplayNavigator);

        if (payload.Length > 0 && TopLevel.GetTopLevel(surface)?.Clipboard is { } clipboard)
        {
            _lastWholeLineClipboardPayload = isWholeLine ? payload : null;
            await clipboard.SetTextAsync(payload);
        }
    }

    public async Task PasteFromClipboardAsync()
    {
        EditorSession session = surface.Session;
        if (session.Current.IsReadOnly || TopLevel.GetTopLevel(surface)?.Clipboard is not { } clipboard)
            return;

        string? text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text))
            return;

        bool isWholeLine = _lastWholeLineClipboardPayload is not null &&
                           string.Equals(_lastWholeLineClipboardPayload, text, StringComparison.Ordinal);
        session.Execute(new PasteText(Rope.FromChars(text), IsWholeLine: isWholeLine), surface.DisplayNavigator);
    }

    private EditorCommand AdaptViewportMotion(EditorCommand command)
    {
        if (command.Value is MoveCaret(var motion, var mode) &&
            motion.Value is VerticalMotion(var dir, _) { IsPage: true })
        {
            int visibleLines = Math.Max(1, (int)Math.Floor(surface.Bounds.Height / Math.Max(1.0, surface.LineHeight)) - 1);
            return new MoveCaret(new VerticalMotion(dir, visibleLines) { IsPage = true }, mode);
        }

        return command;
    }

    private static string ExtractClipboardPayload(EditorSessionState state, out bool isWholeLine)
    {
        Rope text = state.Text;
        SelectionSet selections = state.Selections;
        bool anyNonEmpty = selections.Ranges.Any(static r => !r.IsCaret);

        if (anyNonEmpty)
        {
            isWholeLine = false;
            if (selections.Count == 1)
                return text.DecodeSlice(selections.Primary.Span);

            var sb = new StringBuilder();
            bool first = true;
            foreach (SelectionRange range in selections.Ranges)
            {
                if (range.IsCaret)
                    continue;
                if (!first)
                    sb.Append(state.Document.Buffer.DefaultLineEnding.AsString());
                sb.Append(text.DecodeSlice(range.Span));
                first = false;
            }
            return sb.ToString();
        }

        isWholeLine = true;
        int line = text.ToPosition(selections.Primary.Head).Line;
        ByteOffset lineStart = text.GetLineSpan(line).Start;
        ByteOffset lineEnd = line + 1 < text.LineCount ? text.GetLineSpan(line + 1).Start : text.ByteLength;
        string slice = text.DecodeSlice(new Interval<ByteOffset>(lineStart, lineEnd));
        if (!slice.EndsWith('\n') && !slice.EndsWith('\r'))
            slice += state.Document.Buffer.DefaultLineEnding.AsString();
        return slice;
    }

    private static string StripNonPrintableControlChars(string input)
    {
        bool needsFilter = false;
        foreach (char c in input)
        {
            if (c < 0x20 || c == 0x7F)
            {
                needsFilter = true;
                break;
            }
        }

        if (!needsFilter)
            return input;

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c >= 0x20 && c != 0x7F)
                sb.Append(c);
        }

        return sb.ToString();
    }
}
