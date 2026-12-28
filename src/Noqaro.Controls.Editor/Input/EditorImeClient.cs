using System.Text;
using Avalonia;
using Avalonia.Input.TextInput;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

internal sealed class EditorImeClient(EditorSurface surface) : TextInputMethodClient
{
    public override Visual TextViewVisual => surface;
    public override bool SupportsPreedit => true;
    public override bool SupportsSurroundingText => true;

    public override Rect CursorRectangle => surface.GetPrimaryCaretRect();

    public override string SurroundingText
    {
        get
        {
            GetCurrentLineAndSelection(out string lineText, out _);
            return lineText;
        }
    }

    public override TextSelection Selection
    {
        get
        {
            GetCurrentLineAndSelection(out _, out TextSelection selection);
            return selection;
        }
        set { }
    }

    public override void SetPreeditText(string? preeditText) =>
        SetPreeditText(preeditText, preeditText?.Length);

    public override void SetPreeditText(string? preeditText, int? cursorPos)
    {
        if (string.IsNullOrEmpty(preeditText))
        {
            if (surface.Session.Current.Composition.IsActive)
                surface.Session.Execute(new SetComposition(CompositionOverlay.None), surface.DisplayNavigator);
        }
        else
        {
            int clampedChars = Math.Clamp(cursorPos ?? preeditText.Length, 0, preeditText.Length);
            int caretBytes = Encoding.UTF8.GetByteCount(preeditText.AsSpan(0, clampedChars));
            var composition = new ActiveComposition(Rope.FromChars(preeditText), caretBytes);
            surface.Session.Execute(new SetComposition(composition), surface.DisplayNavigator);
        }

        RaiseCursorRectangleChanged();
        RaiseSurroundingTextChanged();
    }

    public void NotifyLayoutOrSelectionChanged()
    {
        RaiseCursorRectangleChanged();
        RaiseSurroundingTextChanged();
        RaiseSelectionChanged();
    }

    private void GetCurrentLineAndSelection(out string lineText, out TextSelection selection)
    {
        EditorSessionState state = surface.Session.Current;
        Rope text = state.Text;
        if (text.IsEmpty)
        {
            lineText = string.Empty;
            selection = new TextSelection(0, 0);
            return;
        }

        SelectionRange primary = state.Selections.Primary;
        int line = text.ToPosition(primary.Head).Line;
        Interval<ByteOffset> lineSpan = text.GetLineSpan(line);
        lineText = text.DecodeSlice(lineSpan);

        ByteOffset clampedHead = new(Math.Clamp(primary.Head.Value, lineSpan.Start.Value, lineSpan.End.Value));
        ByteOffset clampedAnchor = new(Math.Clamp(primary.Anchor.Value, lineSpan.Start.Value, lineSpan.End.Value));

        int headCharOffset = MeasureUtf16UnitsForBytes(lineText, clampedHead - lineSpan.Start);
        int anchorCharOffset = MeasureUtf16UnitsForBytes(lineText, clampedAnchor - lineSpan.Start);
        selection = new TextSelection(Math.Min(headCharOffset, anchorCharOffset), Math.Max(headCharOffset, anchorCharOffset));
    }

    private static int MeasureUtf16UnitsForBytes(string lineText, int targetBytes)
    {
        if (targetBytes <= 0 || lineText.Length == 0)
            return 0;

        int accBytes = 0;
        int charIdx = 0;
        while (charIdx < lineText.Length && accBytes < targetBytes)
        {
            char ch = lineText[charIdx];
            int units = char.IsHighSurrogate(ch) && charIdx + 1 < lineText.Length && char.IsLowSurrogate(lineText[charIdx + 1]) ? 2 : 1;
            int bytes = units == 2 ? 4 : (ch < 0x80 ? 1 : (ch < 0x800 ? 2 : 3));
            if (accBytes + bytes > targetBytes)
                break;

            accBytes += bytes;
            charIdx += units;
        }

        return charIdx;
    }
}
