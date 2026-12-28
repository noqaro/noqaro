using Avalonia.Input;
using Noqaro.Jewel.Controls.Models;

namespace Noqaro.Jewel.Controls.Selection;

public interface ITreeDataGridSelectionInteraction
{
    event EventHandler? SelectionChanged;

    bool IsCellSelected(int columnIndex, int rowIndex) => false;

    bool IsRowSelected(ITreeDataGridRowModel rowModel) => false;

    bool IsRowSelected(int rowIndex) => false;

    void OnKeyDown(TreeDataGrid sender, KeyEventArgs e) { }

    void OnPreviewKeyDown(TreeDataGrid sender, KeyEventArgs e) { }

    void OnKeyUp(TreeDataGrid sender, KeyEventArgs e) { }

    void OnTextInput(TreeDataGrid sender, TextInputEventArgs e) { }

    void OnPointerPressed(TreeDataGrid sender, PointerPressedEventArgs e) { }

    void OnPointerMoved(TreeDataGrid sender, PointerEventArgs e) { }

    void OnPointerReleased(TreeDataGrid sender, PointerReleasedEventArgs e) { }
}
