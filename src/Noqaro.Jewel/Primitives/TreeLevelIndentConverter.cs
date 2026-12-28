using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace Noqaro.Jewel.Primitives;

public sealed class TreeLevelIndentConverter : IValueConverter
{
    public static TreeLevelIndentConverter Instance { get; } = new();

    public double Indent { get; set; } = 16.0;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var step = parameter is double d ? d : Indent;
        return value is int level and > 0
            ? new Thickness(level * step, 0, 0, 0)
            : default(Thickness);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
