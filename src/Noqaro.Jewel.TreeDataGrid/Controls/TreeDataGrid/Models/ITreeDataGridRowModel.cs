using Avalonia.Controls;

namespace Noqaro.Jewel.Controls.Models;

public interface ITreeDataGridRowModel
{
    object? Header { get; }

    GridLength Height { get; set; }

    object? Model { get; }

    int ModelIndex { get; }

    IndexPath ModelIndexPath { get; }
}
