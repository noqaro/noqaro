using Avalonia.Layout;

namespace Noqaro.Jewel.Controls.Models;

public interface ITreeDataGridCellModel
{
    bool CanEdit { get; }

    BeginEditGestures EditGestures { get; }

    object? Value { get; }

    HorizontalAlignment HorizontalContentAlignment { get; }

    VerticalAlignment VerticalContentAlignment { get; }
}
