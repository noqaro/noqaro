using System.Collections.Immutable;
using Avalonia.Input;
using Noqaro.Controls.Editor.Display;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Go-to-definition (<c>F12</c> / <c>Ctrl+Click</c>) and symbol occurrence highlighting backed by <see cref="INavigationSource"/>.
/// </summary>
public sealed class NavigationFeature : IEditorFeature, IEditorInputHandler
{
    private readonly INavigationSource _source;
    private EditorView? _editor;
    private IDisposable? _inputReg;
    private IDisposable? _caretSub;
    private CancellationTokenSource? _probeCts;
    private CancellationTokenSource? _highlightCts;

    public int Priority => 150;
    public event Action<ExternalNavigationDestination>? ExternalNavigationRequested;

    public NavigationFeature(INavigationSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public void Attach(EditorView editor)
    {
        Detach();
        _editor = editor;
        _inputReg = editor.Inputs.Register(this);
        _caretSub = editor.Session.State
            .Select(static s => (s.Document.Version.Revision, s.Selections.Primary.Head))
            .DistinctUntilChanged()
            .Subscribe(_ => RefreshDocumentHighlights());
    }

    public void Detach()
    {
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = null;

        _highlightCts?.Cancel();
        _highlightCts?.Dispose();
        _highlightCts = null;

        if (_editor is not null)
        {
            _editor.Session.ClearActiveLink();
            _editor.Session.Document.ClearStyleLayer(LayerKey<StyleSpan>.DocumentHighlights);
        }

        _caretSub?.Dispose();
        _caretSub = null;
        _inputReg?.Dispose();
        _inputReg = null;
        _editor = null;
    }

    public bool OnKeyDown(in EditorKeyContext context)
    {
        KeyModifiers mods = context.Event.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);
        if (context.Event.Key == Key.F12 && mods == KeyModifiers.None)
        {
            _ = GoToDefinitionAtAsync(context.Session.Current.Selections.Primary.Head);
            return true;
        }

        return false;
    }

    public bool OnPointerMoved(in EditorPointerContext context)
    {
        bool ctrlDown = (context.Event.KeyModifiers & KeyModifiers.Control) != 0;
        if (!ctrlDown || context.Hit.Value is not TextHit textHit)
        {
            if (context.Session.Current.ActiveLink != ActiveLinkState.None)
                context.Session.ClearActiveLink();
            return false;
        }

        _probeCts?.Cancel();
        _probeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _probeCts = cts;
        _ = ProbeLinkAsync(context.Session, textHit.Offset, cts.Token);
        return false;
    }

    public bool OnPointerPressed(in EditorPointerContext context)
    {
        bool ctrlClick = (context.Event.KeyModifiers & KeyModifiers.Control) != 0 &&
                         context.Event.GetCurrentPoint(context.Editor).Properties.IsLeftButtonPressed;
        if (!ctrlClick || context.Hit.Value is not TextHit textHit)
            return false;

        context.Session.ClearActiveLink();
        _ = GoToDefinitionAtAsync(textHit.Offset);
        return true;
    }

    public void OnFocusLost() => _editor?.Session.ClearActiveLink();

    public async Task GoToDefinitionAtAsync(ByteOffset offset)
    {
        if (_editor is null)
            return;

        DocumentSnapshot snapshot = _editor.Session.Current.Document;
        NavigationDestination dest = await _source.ResolveDefinitionAsync(snapshot, offset);
        if (_editor is null)
            return;

        switch (dest.Value)
        {
            case SameDocumentDestination(var targetOffset, var selSpan):
            {
                Rope liveText = _editor.Session.Current.Text;
                SelectionSet nextSel = !selSpan.IsEmpty
                    ? SelectionSet.Single(new SelectionRange(
                        new ByteOffset(Math.Clamp(selSpan.Start.Value, 0, liveText.ByteLength.Value)),
                        new ByteOffset(Math.Clamp(selSpan.End.Value, 0, liveText.ByteLength.Value))))
                    : SelectionSet.Caret(new ByteOffset(Math.Clamp(targetOffset.Value, 0, liveText.ByteLength.Value)));

                _editor.Session.Execute(new SetSelections(nextSel));
                _editor.RevealPrimaryCaret();
                break;
            }

            case ExternalNavigationDestination external:
                ExternalNavigationRequested?.Invoke(external);
                break;
        }
    }

    private async Task ProbeLinkAsync(EditorSession session, ByteOffset offset, CancellationToken ct)
    {
        NavigationLinkResult result;
        try
        {
            result = await _source.ProbeLinkAsync(session.Current.Document, offset, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested || _editor is null)
            return;

        if (result.Value is NavigationLinkFound(var linkSpan) && !linkSpan.IsEmpty)
            session.SetActiveLink(linkSpan);
        else
            session.ClearActiveLink();
    }

    private void RefreshDocumentHighlights()
    {
        if (_editor is null)
            return;

        _highlightCts?.Cancel();
        _highlightCts?.Dispose();
        var cts = new CancellationTokenSource();
        _highlightCts = cts;

        EditorSessionState state = _editor.Session.Current;
        _ = QueryDocumentHighlightsAsync(state.Document, state.Selections.Primary.Head, cts.Token);
    }

    private async Task QueryDocumentHighlightsAsync(DocumentSnapshot snapshot, ByteOffset caret, CancellationToken ct)
    {
        ImmutableArray<DocumentHighlightSpan> highlights;
        try
        {
            highlights = await _source.ProvideDocumentHighlightsAsync(snapshot, caret, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested || _editor is null)
            return;

        if (highlights.IsDefaultOrEmpty)
        {
            _editor.Session.Document.ClearStyleLayer(LayerKey<StyleSpan>.DocumentHighlights);
            return;
        }

        var styles = ImmutableArray.CreateBuilder<StyleSpan>(highlights.Length);
        foreach (DocumentHighlightSpan hl in highlights)
        {
            if (hl.Span.IsEmpty)
                continue;

            StyleClassId cls = hl.Kind == DocumentHighlightKind.Write
                ? StyleClassId.DocumentHighlightWrite
                : StyleClassId.DocumentHighlightRead;
            styles.Add(new StyleSpan(hl.Span, cls));
        }

        _editor.Session.Document.SetStyleLayer(LayerKey<StyleSpan>.DocumentHighlights, snapshot.Bind(styles.ToImmutable()));
    }
}
