using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Noqaro.Jewel;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Anchored inline symbol rename box (<c>F2</c>) backed by <see cref="IInlineRenameSource"/>.
/// </summary>
public sealed class InlineRenameFeature : IEditorFeature, IEditorInputHandler
{
    private readonly IInlineRenameSource _source;
    private EditorView? _editor;
    private IDisposable? _inputReg;
    private CancellationTokenSource? _cts;
    private OverlayHandle? _overlayHandle;
    private TextBox? _renameBox;
    private Anchor _symbolAnchor;

    public int Priority => 350;
    public bool IsRenaming => _overlayHandle is { IsOpen: true };

    public InlineRenameFeature(IInlineRenameSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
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
        Cancel();
        _inputReg?.Dispose();
        _inputReg = null;
        _editor = null;
    }

    public void StartRename()
    {
        if (_editor is null || _editor.Session.Current.IsReadOnly)
            return;

        _cts?.Cancel();
        _cts?.Dispose();
        var cts = new CancellationTokenSource();
        _cts = cts;

        EditorSessionState state = _editor.Session.Current;
        _ = PrepareAndOpenAsync(state.Document, state.Selections.Primary.Head, cts.Token);
    }

    public void Cancel()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _overlayHandle?.Close();
        _overlayHandle = null;
        _renameBox = null;
    }

    public bool OnKeyDown(in EditorKeyContext context)
    {
        KeyModifiers mods = context.Event.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);
        if (context.Event.Key == Key.F2 && mods == KeyModifiers.None)
        {
            StartRename();
            return true;
        }

        if (IsRenaming && context.Event.Key == Key.Escape)
        {
            Cancel();
            _editor?.FocusSurface();
            return true;
        }

        return false;
    }

    private async Task PrepareAndOpenAsync(DocumentSnapshot snapshot, ByteOffset caret, CancellationToken ct)
    {
        RenameTarget target;
        try
        {
            target = await _source.PrepareRenameAsync(snapshot, caret, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested || _editor is null || target.Value is not RenamePrepared(var span, var initialName))
            return;

        Cancel();
        _symbolAnchor = snapshot.Buffer.CreateAnchor(span.Start, Affinity.Forward);

        _renameBox = new TextBox
        {
            Text = initialName,
            MinWidth = 180,
            MaxWidth = 300,
            FontFamily = _editor.Options.FontFamily,
            FontSize = 12.5
        };

        var confirmBtn = new IconActionButton
        {
            Icon = AllIconsKeys.Actions.Checked,
            IconSize = 14,
            Width = 24,
            Height = 24,
            MinWidth = 24,
            MinHeight = 24,
            Focusable = false
        };
        ToolTip.SetTip(confirmBtn, EditorLocalization.RenameConfirmTooltip);
        confirmBtn.Click += (_, _) => _ = CommitRenameAsync();

        var cancelBtn = new IconActionButton
        {
            Icon = AllIconsKeys.General.CloseSmall,
            IconSize = 14,
            Width = 24,
            Height = 24,
            MinWidth = 24,
            MinHeight = 24,
            Focusable = false
        };
        ToolTip.SetTip(cancelBtn, EditorLocalization.RenameCancelTooltip);
        cancelBtn.Click += (_, _) =>
        {
            Cancel();
            _editor?.FocusSurface();
        };

        _renameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _ = CommitRenameAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Cancel();
                _editor?.FocusSurface();
                e.Handled = true;
            }
        };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(_renameBox);
        row.Children.Add(confirmBtn);
        row.Children.Add(cancelBtn);

        var card = new Border
        {
            Padding = new Thickness(6, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = ResolveResourceBrush("JewelPopupBackgroundBrush", _editor.Surface?.Palette.StickyHeaderBackground ?? Brushes.Black),
            BorderBrush = ResolveResourceBrush("JewelPopupBorderBrush", _editor.Surface?.Palette.StickyHeaderBorder ?? Brushes.Gray),
            Child = row
        };

        _overlayHandle = _editor.Overlays.Show(
            card,
            new CrdtOverlayAnchor(_symbolAnchor),
            new OverlayOptions(OverlayPlacement.BelowOrAbove, Gap: 3.0));

        Dispatcher.UIThread.Post(() =>
        {
            if (_renameBox is not null)
            {
                _renameBox.Focus();
                _renameBox.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    private async Task CommitRenameAsync()
    {
        if (_editor is null || _renameBox is null)
            return;

        string newName = (_renameBox.Text ?? string.Empty).Trim();
        if (newName.Length == 0)
        {
            OutlineAssist.SetOutline(_renameBox, OutlineKind.Error);
            return;
        }

        DocumentSnapshot snapshot = _editor.Session.Current.Document;
        ByteOffset symbolOffset = snapshot.Buffer.ResolveAnchor(_symbolAnchor);

        RenamePlan plan;
        try
        {
            plan = await _source.ComputeRenameAsync(snapshot, symbolOffset, newName);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_editor is null || _renameBox is null)
            return;

        switch (plan.Value)
        {
            case RenameRejected(var errMsg):
                OutlineAssist.SetOutline(_renameBox, OutlineKind.Error);
                OutlineAssist.SetValidationMessage(_renameBox, errMsg);
                return;

            case RenameEdits(var edits):
            {
                Cancel();
                if (!edits.IsDefaultOrEmpty)
                {
                    EditorSession session = _editor.Session;
                    Rope curText = session.Current.Text;
                    var sorted = edits.Sort(static (a, b) => a.Span.Start.CompareTo(b.Span.Start));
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

                _editor.FocusSurface();
                break;
            }
        }
    }

    private static IBrush ResolveResourceBrush(string key, IBrush fallback) =>
        Application.Current is not null &&
        Application.Current.TryFindResource(key, Application.Current.ActualThemeVariant, out object? res) &&
        res is IBrush b
            ? b
            : fallback;
}
