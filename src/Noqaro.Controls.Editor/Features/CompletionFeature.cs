using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Code completion popup backed by <see cref="ICompletionSource"/>.
/// </summary>
public sealed class CompletionFeature : IEditorFeature, IEditorInputHandler
{
    private sealed record ScoredItem(
        CompletionItem Item,
        int Score,
        ImmutableArray<int> MatchedIndices);

    private readonly ICompletionSource _source;
    private EditorView? _editor;
    private IDisposable? _inputReg;
    private IDisposable? _stateSub;
    private CancellationTokenSource? _requestCts;
    private CancellationTokenSource? _resolveCts;

    private OverlayHandle? _popupHandle;
    private OverlayHandle? _docHandle;
    private ListBox? _listBox;
    private TextBlock? _docTextBlock;

    private AnchoredInterval _anchoredSpan;
    private ImmutableArray<CompletionItem> _rawItems = [];
    private ImmutableArray<ScoredItem> _filteredItems = [];
    private bool _isIncomplete;
    private bool _committing;

    public int Priority => 300;
    public bool AutoTriggerOnIdentifierTyping { get; set; } = true;
    public bool IsSessionOpen => _popupHandle is { IsOpen: true };

    public CompletionFeature(ICompletionSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public void Attach(EditorView editor)
    {
        Detach();
        _editor = editor;
        _inputReg = editor.Inputs.Register(this);
        _stateSub = editor.Session.State.Subscribe(OnSessionStateChanged);
    }

    public void Detach()
    {
        Dismiss();
        _stateSub?.Dispose();
        _stateSub = null;
        _inputReg?.Dispose();
        _inputReg = null;
        _editor = null;
    }

    public void Trigger(CompletionTriggerKind kind = CompletionTriggerKind.Invoked, char triggerChar = '\0')
    {
        if (_editor is null || _editor.Session.Current.IsReadOnly)
            return;

        _requestCts?.Cancel();
        _requestCts?.Dispose();
        var cts = new CancellationTokenSource();
        _requestCts = cts;

        EditorSessionState state = _editor.Session.Current;
        var ctx = new CompletionContext(state.Document, state.Selections.Primary.Head, kind, triggerChar);
        _ = RunCompletionQueryAsync(ctx, cts.Token);
    }

    public void Dismiss()
    {
        _requestCts?.Cancel();
        _requestCts?.Dispose();
        _requestCts = null;

        _resolveCts?.Cancel();
        _resolveCts?.Dispose();
        _resolveCts = null;

        _docHandle?.Close();
        _docHandle = null;
        _popupHandle?.Close();
        _popupHandle = null;
        _listBox = null;
        _docTextBlock = null;
        _rawItems = [];
        _filteredItems = [];
    }

    public bool OnKeyDown(in EditorKeyContext context)
    {
        KeyModifiers mods = context.Event.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);

        if (context.Event.Key == Key.Space && mods == KeyModifiers.Control)
        {
            Trigger(CompletionTriggerKind.Invoked);
            return true;
        }

        if (!IsSessionOpen || _listBox is null || _filteredItems.IsEmpty)
            return false;

        switch (context.Event.Key)
        {
            case Key.Down when mods == KeyModifiers.None:
                _listBox.SelectedIndex = (_listBox.SelectedIndex + 1) % _filteredItems.Length;
                _listBox.ScrollIntoView(_listBox.SelectedIndex);
                return true;

            case Key.Up when mods == KeyModifiers.None:
                _listBox.SelectedIndex = (_listBox.SelectedIndex - 1 + _filteredItems.Length) % _filteredItems.Length;
                _listBox.ScrollIntoView(_listBox.SelectedIndex);
                return true;

            case Key.PageDown when mods == KeyModifiers.None:
                _listBox.SelectedIndex = Math.Min(_filteredItems.Length - 1, Math.Max(0, _listBox.SelectedIndex) + 8);
                _listBox.ScrollIntoView(_listBox.SelectedIndex);
                return true;

            case Key.PageUp when mods == KeyModifiers.None:
                _listBox.SelectedIndex = Math.Max(0, _listBox.SelectedIndex - 8);
                _listBox.ScrollIntoView(_listBox.SelectedIndex);
                return true;

            case Key.Return when mods == KeyModifiers.None:
            case Key.Tab when mods == KeyModifiers.None:
                CommitSelected();
                return true;

            case Key.Escape when mods == KeyModifiers.None:
                Dismiss();
                return true;

            default:
                return false;
        }
    }

    public bool OnTextInput(in EditorTextContext context)
    {
        if (context.Session.Current.IsReadOnly || string.IsNullOrEmpty(context.Event.Text) || context.Event.Text.Length != 1)
            return false;

        char ch = context.Event.Text[0];
        bool isTrigger = _source.TriggerCharacters.Contains(ch);
        bool isIdentChar = char.IsLetterOrDigit(ch) || ch == '_';

        if (isTrigger)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => Trigger(CompletionTriggerKind.TriggerCharacter, ch),
                Avalonia.Threading.DispatcherPriority.Input);
        }
        else if (!IsSessionOpen && AutoTriggerOnIdentifierTyping && (char.IsLetter(ch) || ch == '_'))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => Trigger(CompletionTriggerKind.Invoked),
                Avalonia.Threading.DispatcherPriority.Input);
        }
        else if (IsSessionOpen && !isIdentChar)
        {
            Dismiss();
        }

        return false;
    }

    public void OnFocusLost() => Dismiss();

    private async Task RunCompletionQueryAsync(CompletionContext ctx, CancellationToken ct)
    {
        CompletionResponse response;
        try
        {
            response = await _source.ProvideCompletionsAsync(ctx, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested || _editor is null)
            return;

        if (response.Items.IsEmpty)
        {
            Dismiss();
            return;
        }

        EditorSessionState liveState = _editor.Session.Current;
        CollaborativeBuffer basisBuf = ctx.Document.Buffer;

        Interval<ByteOffset> clampedBasis = new(
            new ByteOffset(Math.Clamp(response.ApplicableSpan.Start.Value, 0, basisBuf.Text.ByteLength.Value)),
            new ByteOffset(Math.Clamp(response.ApplicableSpan.End.Value, 0, basisBuf.Text.ByteLength.Value)));

        _anchoredSpan = AnchoredInterval.Capture(basisBuf, clampedBasis, Affinity.Backward, Affinity.Forward);
        _rawItems = response.Items;
        _isIncomplete = response.IsIncomplete;

        RefilterAndPresent(liveState);
    }

    private void OnSessionStateChanged(EditorSessionState state)
    {
        if (_committing || !IsSessionOpen)
            return;

        Interval<ByteOffset> resolved = _anchoredSpan.Resolve(state.Document.Buffer);
        ByteOffset caret = state.Selections.Primary.Head;

        if (caret < resolved.Start || caret > resolved.End)
        {
            Dismiss();
            return;
        }

        string prefix = state.Text.DecodeSlice(new Interval<ByteOffset>(resolved.Start, caret));
        foreach (char c in prefix)
        {
            if (!char.IsLetterOrDigit(c) && c != '_')
            {
                Dismiss();
                return;
            }
        }

        if (_isIncomplete)
        {
            Trigger(CompletionTriggerKind.Retrigger);
            return;
        }

        RefilterAndPresent(state);
    }

    private void RefilterAndPresent(EditorSessionState state)
    {
        if (_editor is null || _rawItems.IsEmpty)
        {
            Dismiss();
            return;
        }

        Interval<ByteOffset> span = _anchoredSpan.Resolve(state.Document.Buffer);
        ByteOffset caret = state.Selections.Primary.Head;
        if (caret < span.Start || caret > span.End)
        {
            Dismiss();
            return;
        }

        string query = state.Text.DecodeSlice(new Interval<ByteOffset>(span.Start, caret));
        var scored = new List<ScoredItem>(_rawItems.Length);

        foreach (CompletionItem item in _rawItems)
        {
            if (FuzzyCompletionMatcher.TryScore(query.AsSpan(), item.EffectiveFilterText.AsSpan(), out int s, out ImmutableArray<int> indices))
                scored.Add(new ScoredItem(item, s, indices));
        }

        if (scored.Count == 0)
        {
            Dismiss();
            return;
        }

        scored.Sort(static (a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Item.EffectiveSortText, b.Item.EffectiveSortText);
        });

        _filteredItems = [.. scored];
        EnsurePopupCreated(span.Start);
        PopulateListItems();
    }

    private void EnsurePopupCreated(ByteOffset anchorOffset)
    {
        if (_editor is null)
            return;

        if (_popupHandle is { IsOpen: true })
        {
            _popupHandle.UpdateAnchor(new OffsetOverlayAnchor(anchorOffset));
            return;
        }

        _listBox = new ListBox
        {
            MinWidth = 280,
            MaxWidth = 460,
            MaxHeight = 240,
            Focusable = false
        };
        _listBox.Classes.Add("editor-completion-list");
        _listBox.SelectionChanged += OnListSelectionChanged;
        _listBox.DoubleTapped += (_, _) => CommitSelected();

        var container = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = ResolveResourceBrush("JewelPopupBackgroundBrush", _editor.Surface?.Palette.StickyHeaderBackground ?? Brushes.Black),
            BorderBrush = ResolveResourceBrush("JewelPopupBorderBrush", _editor.Surface?.Palette.StickyHeaderBorder ?? Brushes.Gray),
            Child = _listBox
        };

        _popupHandle = _editor.Overlays.Show(
            container,
            new OffsetOverlayAnchor(anchorOffset),
            new OverlayOptions(OverlayPlacement.BelowOrAbove, Gap: 3.0));
    }

    private void PopulateListItems()
    {
        if (_listBox is null || _editor is null)
            return;

        IBrush fg = _editor.Surface?.Palette.Foreground ?? Brushes.White;
        IBrush highlight = _editor.Surface?.Palette.CodeLensHoverForeground ?? Brushes.DeepSkyBlue;
        IBrush detailFg = _editor.Surface?.Palette.InlayForeground ?? Brushes.Gray;

        var rows = new List<ListBoxItem>(_filteredItems.Length);
        foreach (ScoredItem entry in _filteredItems)
        {
            CompletionItem item = entry.Item;
            var badge = new TextBlock
            {
                Text = GetKindGlyph(item.Kind),
                Width = 18,
                FontWeight = FontWeight.SemiBold,
                Foreground = ResolveKindBrush(item.Kind, _editor),
                VerticalAlignment = VerticalAlignment.Center
            };

            var labelBlock = BuildHighlightedLabel(item.Label, entry.MatchedIndices, fg, highlight, item.IsDeprecated);

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("20,*,Auto"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badge, 0);
            Grid.SetColumn(labelBlock, 1);
            grid.Children.Add(badge);
            grid.Children.Add(labelBlock);

            string rightDetail = item.OverloadCount > 0
                ? $"{item.Detail} ({EditorLocalization.FormatCompletionOverloads(item.OverloadCount)})".Trim()
                : item.Detail;

            if (rightDetail.Length > 0)
            {
                var detailBlock = new TextBlock
                {
                    Text = rightDetail,
                    Foreground = detailFg,
                    FontSize = 11.5,
                    Margin = new Thickness(12, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(detailBlock, 2);
                grid.Children.Add(detailBlock);
            }

            rows.Add(new ListBoxItem
            {
                Content = grid,
                Tag = item,
                Focusable = false
            });
        }

        _listBox.ItemsSource = rows;
        _listBox.SelectedIndex = 0;
    }

    private void OnListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_listBox is null || (uint)_listBox.SelectedIndex >= (uint)_filteredItems.Length)
            return;

        CompletionItem selected = _filteredItems[_listBox.SelectedIndex].Item;
        _resolveCts?.Cancel();
        _resolveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _resolveCts = cts;
        _ = UpdateDocumentationSidecarAsync(selected, cts.Token);
    }

    private async Task UpdateDocumentationSidecarAsync(CompletionItem item, CancellationToken ct)
    {
        CompletionItem resolved = item;
        if (string.IsNullOrEmpty(resolved.Documentation))
        {
            try
            {
                resolved = await _source.ResolveCompletionAsync(item, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (ct.IsCancellationRequested || _editor is null || _popupHandle is not { IsOpen: true })
            return;

        if (string.IsNullOrWhiteSpace(resolved.Documentation))
        {
            _docHandle?.Close();
            _docHandle = null;
            _docTextBlock = null;
            return;
        }

        if (_docHandle is { IsOpen: true } && _docTextBlock is not null)
        {
            _docTextBlock.Text = resolved.Documentation;
            _docHandle.Reposition();
            return;
        }

        _docTextBlock = new TextBlock
        {
            Text = resolved.Documentation,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 340,
            Foreground = _editor.Surface?.Palette.Foreground ?? Brushes.White,
            FontSize = 12
        };

        var card = new Border
        {
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = ResolveResourceBrush("JewelPopupBackgroundBrush", _editor.Surface?.Palette.StickyHeaderBackground ?? Brushes.Black),
            BorderBrush = ResolveResourceBrush("JewelPopupBorderBrush", _editor.Surface?.Palette.StickyHeaderBorder ?? Brushes.Gray),
            Child = _docTextBlock
        };

        _docHandle = _editor.Overlays.Show(card, new AttachedOverlayAnchor(_popupHandle), new OverlayOptions(Gap: 4.0));
    }

    private void CommitSelected()
    {
        if (_editor is null || _listBox is null || (uint)_listBox.SelectedIndex >= (uint)_filteredItems.Length)
            return;

        CompletionItem item = _filteredItems[_listBox.SelectedIndex].Item;
        EditorSession session = _editor.Session;
        EditorSessionState state = session.Current;
        Interval<ByteOffset> targetSpan = _anchoredSpan.Resolve(state.Document.Buffer);

        _committing = true;
        try
        {
            Dismiss();

            if (!item.AdditionalEdits.IsDefaultOrEmpty)
            {
                var sorted = item.AdditionalEdits.Sort(static (a, b) => a.Span.Start.CompareTo(b.Span.Start));
                var splices = ImmutableArray.CreateBuilder<Splice>(sorted.Length);
                int shift = 0;

                foreach (CodeActionEdit edit in sorted)
                {
                    if (edit.Span.End <= targetSpan.Start)
                        shift += System.Text.Encoding.UTF8.GetByteCount(edit.Replacement) - (edit.Span.End - edit.Span.Start);

                    Rope deleted = state.Text.Slice(edit.Span);
                    splices.Add(new Splice(edit.Span.Start, deleted, Rope.FromChars(edit.Replacement)));
                }

                ChangeSet cs = ChangeSet.Create(state.Text.ByteLength, splices.MoveToImmutable().AsSpan());
                session.Execute(new ApplyChangeSet(cs));
                targetSpan = new Interval<ByteOffset>(targetSpan.Start + shift, targetSpan.End + shift);
            }

            switch (item.EffectiveInsert.Value)
            {
                case SnippetCompletionInsert(var snippet):
                    session.InsertSnippet(snippet, targetSpan);
                    break;

                case PlainCompletionInsert(var plain):
                {
                    Rope currentText = session.Current.Text;
                    Rope deleted = currentText.Slice(targetSpan);
                    Rope replacement = Rope.FromChars(plain);
                    ByteOffset endCaret = targetSpan.Start + replacement.ByteLength.Value;
                    ChangeSet cs = ChangeSet.Single(currentText.ByteLength, new Splice(targetSpan.Start, deleted, replacement));
                    session.Execute(new ApplyChangeSet(cs, SelectionSet.Caret(endCaret)));
                    break;
                }
            }
        }
        finally
        {
            _committing = false;
        }
    }

    private static TextBlock BuildHighlightedLabel(
        string label,
        ImmutableArray<int> matchedIndices,
        IBrush normalFg,
        IBrush matchFg,
        bool isDeprecated)
    {
        var tb = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        if (isDeprecated)
            tb.TextDecorations = TextDecorations.Strikethrough;

        if (matchedIndices.IsEmpty || tb.Inlines is null)
        {
            tb.Text = label;
            tb.Foreground = normalFg;
            return tb;
        }

        int cursor = 0;
        foreach (int matchIdx in matchedIndices)
        {
            if (matchIdx < cursor || matchIdx >= label.Length)
                continue;

            if (matchIdx > cursor)
                tb.Inlines.Add(new Run(label[cursor..matchIdx]) { Foreground = normalFg });

            tb.Inlines.Add(new Run(label.Substring(matchIdx, 1))
            {
                Foreground = matchFg,
                FontWeight = FontWeight.Bold
            });
            cursor = matchIdx + 1;
        }

        if (cursor < label.Length)
            tb.Inlines.Add(new Run(label[cursor..]) { Foreground = normalFg });

        return tb;
    }

    private static string GetKindGlyph(CompletionItemKind kind) => kind switch
    {
        CompletionItemKind.Method or CompletionItemKind.Function => "ƒ",
        CompletionItemKind.Constructor => "⊕",
        CompletionItemKind.Class or CompletionItemKind.Struct => "C",
        CompletionItemKind.Interface => "I",
        CompletionItemKind.Enum => "E",
        CompletionItemKind.Property => "P",
        CompletionItemKind.Field or CompletionItemKind.Variable => "v",
        CompletionItemKind.Keyword => "k",
        CompletionItemKind.Snippet => "◇",
        CompletionItemKind.Module => "M",
        CompletionItemKind.Constant => "#",
        _ => "•"
    };

    private static IBrush ResolveKindBrush(CompletionItemKind kind, EditorView editor)
    {
        var palette = editor.Surface?.Palette;
        if (palette is null)
            return Brushes.Gray;

        return kind switch
        {
            CompletionItemKind.Method or CompletionItemKind.Function or CompletionItemKind.Constructor => palette.ResolveStyleBrush(StyleClassId.Function),
            CompletionItemKind.Class or CompletionItemKind.Struct or CompletionItemKind.Interface or CompletionItemKind.Enum => palette.ResolveStyleBrush(StyleClassId.Type),
            CompletionItemKind.Keyword => palette.ResolveStyleBrush(StyleClassId.Keyword),
            CompletionItemKind.Property or CompletionItemKind.Field => palette.ResolveStyleBrush(StyleClassId.Property),
            CompletionItemKind.Constant => palette.ResolveStyleBrush(StyleClassId.Number),
            _ => palette.InlayForeground
        };
    }

    private static IBrush ResolveResourceBrush(string key, IBrush fallback) =>
        Application.Current is not null &&
        Application.Current.TryFindResource(key, Application.Current.ActualThemeVariant, out object? res) &&
        res is IBrush b
            ? b
            : fallback;
}
