using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Parameter signature help overlay (<c>Ctrl+Shift+Space</c>) backed by <see cref="ISignatureHelpSource"/>.
/// </summary>
public sealed class SignatureHelpFeature : IEditorFeature, IEditorInputHandler
{
    private readonly ISignatureHelpSource _source;
    private EditorView? _editor;
    private IDisposable? _inputReg;
    private IDisposable? _stateSub;
    private CancellationTokenSource? _queryCts;
    private OverlayHandle? _overlayHandle;
    private SignatureHelp? _currentHelp;
    private int _selectedSignatureIndex;

    public int Priority => 260;
    public bool IsOpen => _overlayHandle is { IsOpen: true };

    public SignatureHelpFeature(ISignatureHelpSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public void Attach(EditorView editor)
    {
        Detach();
        _editor = editor;
        _inputReg = editor.Inputs.Register(this);
        _stateSub = editor.Session.State.Subscribe(_ =>
        {
            if (IsOpen)
                Trigger();
        });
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

    public void Trigger()
    {
        if (_editor is null)
            return;

        _queryCts?.Cancel();
        _queryCts?.Dispose();
        var cts = new CancellationTokenSource();
        _queryCts = cts;

        EditorSessionState state = _editor.Session.Current;
        _ = QuerySignatureAsync(state.Document, state.Selections.Primary.Head, cts.Token);
    }

    public void Dismiss()
    {
        _queryCts?.Cancel();
        _queryCts?.Dispose();
        _queryCts = null;
        _overlayHandle?.Close();
        _overlayHandle = null;
        _currentHelp = null;
    }

    public bool OnKeyDown(in EditorKeyContext context)
    {
        KeyModifiers mods = context.Event.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);

        if (context.Event.Key == Key.Space && mods == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            Trigger();
            return true;
        }

        if (!IsOpen || _currentHelp is null)
            return false;

        if (context.Event.Key == Key.Escape && mods == KeyModifiers.None)
        {
            Dismiss();
            return true;
        }

        if (_currentHelp.Signatures.Length > 1 && mods == KeyModifiers.Alt)
        {
            if (context.Event.Key == Key.Down)
            {
                _selectedSignatureIndex = (_selectedSignatureIndex + 1) % _currentHelp.Signatures.Length;
                PresentHelp(_currentHelp);
                return true;
            }

            if (context.Event.Key == Key.Up)
            {
                _selectedSignatureIndex = (_selectedSignatureIndex - 1 + _currentHelp.Signatures.Length) % _currentHelp.Signatures.Length;
                PresentHelp(_currentHelp);
                return true;
            }
        }

        return false;
    }

    public bool OnTextInput(in EditorTextContext context)
    {
        if (string.IsNullOrEmpty(context.Event.Text) || context.Event.Text.Length != 1)
            return false;

        char ch = context.Event.Text[0];
        if (_source.TriggerCharacters.Contains(ch))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Trigger, Avalonia.Threading.DispatcherPriority.Input);
        }
        else if (IsOpen && _source.RetriggerCharacters.Contains(ch))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Trigger, Avalonia.Threading.DispatcherPriority.Input);
        }

        return false;
    }

    public void OnFocusLost() => Dismiss();

    private async Task QuerySignatureAsync(DocumentSnapshot snapshot, ByteOffset caret, CancellationToken ct)
    {
        SignatureHelpResult result;
        try
        {
            result = await _source.ProvideSignatureHelpAsync(snapshot, caret, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested || _editor is null)
            return;

        if (result.Value is not SignatureHelpFound(var help) || help.Signatures.IsEmpty)
        {
            Dismiss();
            return;
        }

        _currentHelp = help;
        _selectedSignatureIndex = Math.Clamp(help.ActiveSignatureIndex, 0, help.Signatures.Length - 1);
        PresentHelp(help);
    }

    private void PresentHelp(SignatureHelp help)
    {
        if (_editor is null || help.Signatures.IsEmpty)
            return;

        int sigIdx = Math.Clamp(_selectedSignatureIndex, 0, help.Signatures.Length - 1);
        SignatureInformation sig = help.Signatures[sigIdx];
        IBrush fg = _editor.Surface?.Palette.Foreground ?? Brushes.White;
        IBrush accent = _editor.Surface?.Palette.CodeLensHoverForeground ?? Brushes.DeepSkyBlue;
        IBrush muted = _editor.Surface?.Palette.InlayForeground ?? Brushes.Gray;

        var sigText = new TextBlock
        {
            FontFamily = _editor.Options.FontFamily,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 440
        };

        if (help.Signatures.Length > 1 && sigText.Inlines is not null)
        {
            sigText.Inlines.Add(new Run($"[{sigIdx + 1}/{help.Signatures.Length}] ") { Foreground = muted });
        }

        if ((uint)help.ActiveParameterIndex < (uint)sig.Parameters.Length && sigText.Inlines is not null)
        {
            string activeParamLabel = sig.Parameters[help.ActiveParameterIndex].Label;
            int found = sig.Label.IndexOf(activeParamLabel, StringComparison.Ordinal);
            if (found >= 0 && activeParamLabel.Length > 0)
            {
                if (found > 0)
                    sigText.Inlines.Add(new Run(sig.Label[..found]) { Foreground = fg });
                sigText.Inlines.Add(new Run(activeParamLabel) { Foreground = accent, FontWeight = FontWeight.Bold });
                if (found + activeParamLabel.Length < sig.Label.Length)
                    sigText.Inlines.Add(new Run(sig.Label[(found + activeParamLabel.Length)..]) { Foreground = fg });
            }
            else
            {
                sigText.Inlines.Add(new Run(sig.Label) { Foreground = fg });
            }
        }
        else if (sigText.Inlines is not null)
        {
            sigText.Inlines.Add(new Run(sig.Label) { Foreground = fg });
        }
        else
        {
            sigText.Text = sig.Label;
            sigText.Foreground = fg;
        }

        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(sigText);

        string paramDoc = (uint)help.ActiveParameterIndex < (uint)sig.Parameters.Length
            ? sig.Parameters[help.ActiveParameterIndex].Documentation
            : string.Empty;
        string docToDisplay = !string.IsNullOrWhiteSpace(paramDoc) ? paramDoc : sig.Documentation;

        if (!string.IsNullOrWhiteSpace(docToDisplay))
        {
            stack.Children.Add(new TextBlock
            {
                Text = docToDisplay,
                Foreground = muted,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 440
            });
        }

        var card = new Border
        {
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = ResolveResourceBrush("JewelPopupBackgroundBrush", _editor.Surface?.Palette.StickyHeaderBackground ?? Brushes.Black),
            BorderBrush = ResolveResourceBrush("JewelPopupBorderBrush", _editor.Surface?.Palette.StickyHeaderBorder ?? Brushes.Gray),
            Child = stack
        };

        _overlayHandle?.Close();
        _overlayHandle = _editor.Overlays.Show(
            card,
            OverlayAnchor.PrimaryCaret,
            new OverlayOptions(OverlayPlacement.AboveOrBelow, Gap: 4.0));
    }

    private static IBrush ResolveResourceBrush(string key, IBrush fallback) =>
        Application.Current is not null &&
        Application.Current.TryFindResource(key, Application.Current.ActualThemeVariant, out object? res) &&
        res is IBrush b
            ? b
            : fallback;
}
