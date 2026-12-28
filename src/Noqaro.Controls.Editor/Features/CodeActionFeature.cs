using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Quick-fix and refactoring menu (<c>Ctrl+.</c> / <c>Alt+Enter</c>) backed by <see cref="ICodeActionSource"/>.
/// </summary>
public sealed class CodeActionFeature : IEditorFeature, IEditorInputHandler
{
    private readonly ICodeActionSource? _source;
    private EditorView? _editor;
    private IDisposable? _inputReg;
    private CancellationTokenSource? _queryCts;
    private OverlayHandle? _overlayHandle;
    private ListBox? _listBox;
    private ImmutableArray<CodeActionItem> _actions = [];

    public int Priority => 280;
    public bool IsMenuOpen => _overlayHandle is { IsOpen: true };

    public CodeActionFeature(ICodeActionSource? source = null)
    {
        _source = source;
    }

    public void Attach(EditorView editor)
    {
        Detach();
        _editor = editor;
        _inputReg = editor.Inputs.Register(this);
    }

    public void Detach()
    {
        Dismiss();
        _inputReg?.Dispose();
        _inputReg = null;
        _editor = null;
    }

    public void Trigger()
    {
        if (_editor is null || _editor.Session.Current.IsReadOnly)
            return;

        _queryCts?.Cancel();
        _queryCts?.Dispose();
        var cts = new CancellationTokenSource();
        _queryCts = cts;

        EditorSessionState state = _editor.Session.Current;
        _ = QueryAndShowMenuAsync(state.Document, state.Selections.Primary.Span, cts.Token);
    }

    public void Dismiss()
    {
        _queryCts?.Cancel();
        _queryCts?.Dispose();
        _queryCts = null;
        _overlayHandle?.Close();
        _overlayHandle = null;
        _listBox = null;
        _actions = [];
    }

    public bool OnKeyDown(in EditorKeyContext context)
    {
        KeyModifiers mods = context.Event.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);

        if ((context.Event.Key == Key.OemPeriod && mods == KeyModifiers.Control) ||
            (context.Event.Key == Key.Return && mods == KeyModifiers.Alt))
        {
            Trigger();
            return true;
        }

        if (!IsMenuOpen || _listBox is null || _actions.IsEmpty)
            return false;

        switch (context.Event.Key)
        {
            case Key.Down when mods == KeyModifiers.None:
                _listBox.SelectedIndex = (_listBox.SelectedIndex + 1) % _actions.Length;
                return true;

            case Key.Up when mods == KeyModifiers.None:
                _listBox.SelectedIndex = (_listBox.SelectedIndex - 1 + _actions.Length) % _actions.Length;
                return true;

            case Key.Return when mods == KeyModifiers.None:
                ApplySelectedAction();
                return true;

            case Key.Escape when mods == KeyModifiers.None:
                Dismiss();
                return true;

            default:
                return false;
        }
    }

    public bool OnPointerPressed(in EditorPointerContext context)
    {
        if (IsMenuOpen)
            Dismiss();
        return false;
    }

    public void OnFocusLost() => Dismiss();

    private async Task QueryAndShowMenuAsync(DocumentSnapshot snapshot, Interval<ByteOffset> selectionSpan, CancellationToken ct)
    {
        ImmutableArray<DiagnosticSpan> overlappingDiags = CollectOverlappingDiagnostics(snapshot, selectionSpan);
        var items = ImmutableArray.CreateBuilder<CodeActionItem>();

        foreach (DiagnosticSpan diag in overlappingDiags)
        {
            if (diag.EffectiveFix.Value is DiagnosticReplacementFix(var title, var replacement))
            {
                items.Add(new CodeActionItem(
                    title,
                    CodeActionKind.QuickFix,
                    [new CodeActionEdit(diag.Span, replacement.ToString())],
                    IsPreferred: true));
            }
        }

        if (_source is not null)
        {
            try
            {
                ImmutableArray<CodeActionItem> external = await _source.ProvideCodeActionsAsync(snapshot, selectionSpan, overlappingDiags, ct);
                if (!external.IsDefaultOrEmpty)
                    items.AddRange(external);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (ct.IsCancellationRequested || _editor is null)
            return;

        if (items.Count == 0)
        {
            Dismiss();
            return;
        }

        Dismiss();
        _actions = items.ToImmutable();

        IBrush fg = _editor.Surface?.Palette.Foreground ?? Brushes.White;
        _listBox = new ListBox
        {
            MinWidth = 240,
            MaxWidth = 420,
            MaxHeight = 220,
            Focusable = false
        };
        _listBox.Classes.Add("editor-completion-list");
        _listBox.DoubleTapped += (_, _) => ApplySelectedAction();

        var uiItems = new List<ListBoxItem>(_actions.Length);
        foreach (CodeActionItem action in _actions)
        {
            string prefix = action.Kind == CodeActionKind.QuickFix ? "💡 " : "🔧 ";
            uiItems.Add(new ListBoxItem
            {
                Content = new TextBlock
                {
                    Text = prefix + action.Title,
                    Foreground = fg,
                    FontSize = 12
                },
                Focusable = false
            });
        }

        _listBox.ItemsSource = uiItems;
        _listBox.SelectedIndex = 0;

        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = ResolveResourceBrush("JewelPopupBackgroundBrush", _editor.Surface?.Palette.StickyHeaderBackground ?? Brushes.Black),
            BorderBrush = ResolveResourceBrush("JewelPopupBorderBrush", _editor.Surface?.Palette.StickyHeaderBorder ?? Brushes.Gray),
            Child = _listBox
        };

        _overlayHandle = _editor.Overlays.Show(card, OverlayAnchor.PrimaryCaret, new OverlayOptions(OverlayPlacement.BelowOrAbove, Gap: 4.0));
    }

    private void ApplySelectedAction()
    {
        if (_editor is null || _listBox is null || (uint)_listBox.SelectedIndex >= (uint)_actions.Length)
            return;

        CodeActionItem chosen = _actions[_listBox.SelectedIndex];
        Dismiss();

        if (!chosen.Edits.IsDefaultOrEmpty)
        {
            EditorSession session = _editor.Session;
            Rope curText = session.Current.Text;
            var sorted = chosen.Edits.Sort(static (a, b) => a.Span.Start.CompareTo(b.Span.Start));
            var splices = ImmutableArray.CreateBuilder<Splice>(sorted.Length);

            foreach (CodeActionEdit edit in sorted)
            {
                Interval<ByteOffset> clamped = new(
                    new ByteOffset(Math.Clamp(edit.Span.Start.Value, 0, curText.ByteLength.Value)),
                    new ByteOffset(Math.Clamp(edit.Span.End.Value, 0, curText.ByteLength.Value)));
                splices.Add(new Splice(clamped.Start, curText.Slice(clamped), Rope.FromChars(edit.Replacement)));
            }

            ChangeSet cs = ChangeSet.Create(curText.ByteLength, splices.MoveToImmutable().AsSpan());
            session.Execute(new ApplyChangeSet(cs));
        }

        chosen.CustomCallback?.Invoke();
    }

    private static ImmutableArray<DiagnosticSpan> CollectOverlappingDiagnostics(
        DocumentSnapshot snapshot,
        Interval<ByteOffset> selectionSpan)
    {
        Interval<ByteOffset> query = selectionSpan.IsEmpty
            ? new Interval<ByteOffset>(selectionSpan.Start, ByteOffset.Min(snapshot.Text.ByteLength, selectionSpan.Start + 1))
            : selectionSpan;

        var builder = ImmutableArray.CreateBuilder<DiagnosticSpan>();
        foreach (DecorationLayer<DiagnosticSpan, DiagnosticPayload> layer in snapshot.DiagnosticLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;

            foreach (var (span, payload) in layer.Tree.QueryOverlapping(query))
            {
                builder.Add(new DiagnosticSpan(
                    span,
                    payload.Severity,
                    payload.Message,
                    payload.Code,
                    payload.SuggestedFix,
                    payload.Tags));
            }
        }

        return builder.ToImmutable();
    }

    private static IBrush ResolveResourceBrush(string key, IBrush fallback) =>
        Application.Current is not null &&
        Application.Current.TryFindResource(key, Application.Current.ActualThemeVariant, out object? res) &&
        res is IBrush b
            ? b
            : fallback;
}
