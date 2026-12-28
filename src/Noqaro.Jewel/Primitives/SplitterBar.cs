using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;

namespace Noqaro.Jewel.Primitives;

[TemplatePart("PART_Line", typeof(Border))]
[PseudoClasses(":horizontal", ":vertical")]
public class SplitterBar : Thumb
{
    public static readonly StyledProperty<Orientation> OrientationProperty =
        AvaloniaProperty.Register<SplitterBar, Orientation>(nameof(Orientation), Orientation.Horizontal);

    static SplitterBar()
    {
        OrientationProperty.Changed.AddClassHandler<SplitterBar>((bar, _) => bar.UpdateOrientationState());
    }

    public SplitterBar()
    {
        UpdateOrientationState();
    }

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    private void UpdateOrientationState()
    {
        var isHorizontal = Orientation == Orientation.Horizontal;
        PseudoClasses.Set(":horizontal", isHorizontal);
        PseudoClasses.Set(":vertical", !isHorizontal);
        Cursor = new Cursor(isHorizontal ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth);
    }
}
