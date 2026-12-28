using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Noqaro.Jewel.Assists;

namespace Noqaro.Jewel.Controls;

public partial class TreeDataGrid
{
    public object? EmptyContent
    {
        get => GetValue(EmptyContentProperty);
        set => SetValue(EmptyContentProperty, value);
    }

    public IDataTemplate? EmptyContentTemplate
    {
        get => GetValue(EmptyContentTemplateProperty);
        set => SetValue(EmptyContentTemplateProperty, value);
    }

    private void UpdateEmptyPseudoClass() =>
        ((IPseudoClasses)Classes).Set(":empty", Rows is null || Rows.Count == 0);

    bool ISpeedSearchTarget.ApplySpeedSearch(string query, bool filterMode) =>
        JumpToRowMatch(query, startIndex: 0, forward: true);

    bool ISpeedSearchTarget.JumpSpeedSearchMatch(string query, bool forward)
    {
        if (Rows is null || Rows.Count == 0)
        {
            return false;
        }

        var current = SelectedIndex.Count > 0
            ? Rows.ModelIndexToRowIndex(SelectedIndex)
            : -1;
        var start = forward
            ? (current + 1) % Rows.Count
            : (current <= 0 ? Rows.Count - 1 : current - 1);
        return JumpToRowMatch(query, start, forward);
    }

    void ISpeedSearchTarget.ClearSpeedSearch()
    {
    }

    private bool JumpToRowMatch(string query, int startIndex, bool forward)
    {
        if (Rows is null || Rows.Count == 0 || string.IsNullOrEmpty(query))
        {
            return false;
        }

        var selector = SpeedSearch.GetItemTextSelector(this);
        var count = Rows.Count;
        for (var step = 0; step < count; step++)
        {
            var rowIndex = forward
                ? (startIndex + step) % count
                : ((startIndex - step) % count + count) % count;

            var row = Rows[rowIndex];
            var model = row.Model;
            var text = selector is not null
                ? selector(model)
                : model?.ToString() ?? string.Empty;

            if (!string.IsNullOrEmpty(text) && text.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                var modelIndex = Rows.RowIndexToModelIndex(rowIndex);
                SelectedIndex = modelIndex;
                RowsPresenter?.BringIntoView(rowIndex);
                return true;
            }
        }

        return false;
    }
}
