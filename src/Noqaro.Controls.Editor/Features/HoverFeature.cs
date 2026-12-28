using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Noqaro.Controls.Editor.Display;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Hover tooltip combining diagnostics and <see cref="IHoverSource"/> documentation cards.
/// </summary>
public sealed class HoverFeature : IEditorFeature, IEditorInputHandler
{
    private readonly IHoverSource? _source;
    private EditorView? _editor;
    private IDisposable? _inputReg;
    private IDisposable? _docSub;
    private CancellationTokenSource? _hoverCts;
    private OverlayHandle? _overlayHandle;
    private Interval<ByteOffset> _activeSpan;

    public int Priority => 100;

    public HoverFeature(IHoverSource? source = null)
    {
        _source = source;
    }

    public void Attach(EditorView editor)
    {
        Detach();
        _editor = editor;
        _inputReg = editor.Inputs.Register(this);
        _docSub = editor.Session.Document.Transitions.Subscribe(tr =>
        {
            if (!tr.VisibleChanges.IsIdentity)
                Dismiss();
        });
    }

    public void Detach()
    {
        Dismiss();
        _docSub?.Dispose();
        _docSub = null;
        _inputReg?.Dispose();
        _inputReg = null;
        _editor = null;
    }

    public void Dismiss()
    {
        _hoverCts?.Cancel();
        _hoverCts?.Dispose();
        _hoverCts = null;
        _overlayHandle?.Close();
        _overlayHandle = null;
        _activeSpan = default;
    }

    public bool OnPointerMoved(in EditorPointerContext context)
    {
        if (_overlayHandle is not { IsOpen: true })
            return false;

        if (context.Hit.Value is not TextHit textHit || !_activeSpan.Contains(textHit.Offset))
            Dismiss();

        return false;
    }

    public bool OnPointerPressed(in EditorPointerContext context)
    {
        Dismiss();
        return false;
    }

    public bool OnKeyDown(in EditorKeyContext context)
    {
        if (context.Event.Key == Avalonia.Input.Key.Escape && _overlayHandle is { IsOpen: true })
        {
            Dismiss();
            return true;
        }
        return false;
    }

    public void OnHover(in EditorHoverContext context)
    {
        if (context.Hit.Value is not TextHit textHit)
            return;

        if (_overlayHandle is { IsOpen: true } && _activeSpan.Contains(textHit.Offset))
            return;

        _hoverCts?.Cancel();
        _hoverCts?.Dispose();
        var cts = new CancellationTokenSource();
        _hoverCts = cts;
        _ = QueryAndPresentHoverAsync(context.Session, textHit.Offset, cts.Token);
    }

    public void OnFocusLost() => Dismiss();

    private async Task QueryAndPresentHoverAsync(EditorSession session, ByteOffset offset, CancellationToken ct)
    {
        DocumentSnapshot snapshot = session.Current.Document;
        var diagMatches = CollectDiagnosticsAt(snapshot, offset);

        HoverResult providerResult = HoverResult.None;
        if (_source is not null)
        {
            try
            {
                providerResult = await _source.ProvideHoverAsync(snapshot, offset, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (ct.IsCancellationRequested || _editor is null)
            return;

        if (diagMatches.Count == 0 && providerResult.Value is NoHover)
        {
            Dismiss();
            return;
        }

        var stack = new StackPanel { Spacing = 6, MaxWidth = 460 };
        IBrush fg = _editor.Surface?.Palette.Foreground ?? Brushes.White;
        IBrush codeBg = _editor.Surface?.Palette.InlayBackground ?? Brushes.DarkSlateGray;
        Interval<ByteOffset> targetSpan = new(offset, ByteOffset.Min(snapshot.Text.ByteLength, offset + 1));

        foreach (DiagnosticSpan diag in diagMatches)
        {
            if (!diag.Span.IsEmpty)
                targetSpan = diag.Span;

            var row = new StackPanel { Spacing = 4 };
            string header = string.IsNullOrEmpty(diag.Code) ? diag.Message : $"[{diag.Code}] {diag.Message}";
            row.Children.Add(new TextBlock
            {
                Text = header,
                Foreground = fg,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12
            });

            if (!session.Current.IsReadOnly && diag.EffectiveFix.Value is DiagnosticReplacementFix(var fixTitle, var fixReplacement))
            {
                var fixBtn = new Button
                {
                    Content = fixTitle,
                    Padding = new Thickness(8, 2),
                    FontSize = 11.5,
                    Focusable = false
                };
                Interval<ByteOffset> capturedDiagSpan = diag.Span;
                fixBtn.Click += (_, _) =>
                {
                    Dismiss();
                    Rope curText = session.Current.Text;
                    Interval<ByteOffset> clamped = new(
                        new ByteOffset(Math.Clamp(capturedDiagSpan.Start.Value, 0, curText.ByteLength.Value)),
                        new ByteOffset(Math.Clamp(capturedDiagSpan.End.Value, 0, curText.ByteLength.Value)));
                    ChangeSet cs = ChangeSet.Single(curText.ByteLength, new Splice(clamped.Start, curText.Slice(clamped), fixReplacement));
                    session.Execute(new ApplyChangeSet(cs));
                };
                row.Children.Add(fixBtn);
            }

            stack.Children.Add(row);
        }

        if (providerResult.Value is HoverFound(var info))
        {
            if (!info.Span.IsEmpty)
                targetSpan = info.Span;

            foreach (HoverSection sec in info.Sections)
            {
                if (!string.IsNullOrWhiteSpace(sec.CodePreview))
                {
                    stack.Children.Add(new Border
                    {
                        Background = codeBg,
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(8, 5),
                        Child = new TextBlock
                        {
                            Text = sec.CodePreview,
                            FontFamily = _editor.Options.FontFamily,
                            FontSize = 12,
                            Foreground = fg,
                            TextWrapping = TextWrapping.Wrap
                        }
                    });
                }

                if (!string.IsNullOrWhiteSpace(sec.Title))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = sec.Title,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = fg,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12
                    });
                }

                if (!string.IsNullOrWhiteSpace(sec.Body))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = sec.Body,
                        Foreground = fg,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12
                    });
                }
            }
        }

        Dismiss();
        _activeSpan = targetSpan;

        var card = new Border
        {
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = ResolveResourceBrush("JewelPopupBackgroundBrush", _editor.Surface?.Palette.StickyHeaderBackground ?? Brushes.Black),
            BorderBrush = ResolveResourceBrush("JewelPopupBorderBrush", _editor.Surface?.Palette.StickyHeaderBorder ?? Brushes.Gray),
            Child = stack
        };

        _overlayHandle = _editor.Overlays.Show(
            card,
            new OffsetOverlayAnchor(targetSpan.Start),
            new OverlayOptions(OverlayPlacement.AboveOrBelow, Gap: 4.0));
    }

    private static List<DiagnosticSpan> CollectDiagnosticsAt(DocumentSnapshot snapshot, ByteOffset offset)
    {
        var results = new List<DiagnosticSpan>();
        Interval<ByteOffset> probe = new(offset, ByteOffset.Min(snapshot.Text.ByteLength, offset + 1));

        foreach (DecorationLayer<DiagnosticSpan, DiagnosticPayload> layer in snapshot.DiagnosticLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;

            foreach (var (span, payload) in layer.Tree.QueryOverlapping(probe))
            {
                results.Add(new DiagnosticSpan(
                    span,
                    payload.Severity,
                    payload.Message,
                    payload.Code,
                    payload.SuggestedFix,
                    payload.Tags));
            }
        }

        return results;
    }

    private static IBrush ResolveResourceBrush(string key, IBrush fallback) =>
        Application.Current is not null &&
        Application.Current.TryFindResource(key, Application.Current.ActualThemeVariant, out object? res) &&
        res is IBrush b
            ? b
            : fallback;
}
