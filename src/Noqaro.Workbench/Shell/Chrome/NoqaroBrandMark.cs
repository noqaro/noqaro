using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Noqaro.Workbench.Shell.Chrome;

public enum BrandMarkVariant
{
    Icon,
    Wordmark,
    Lockup,
}

public sealed class NoqaroBrandMark : ContentControl
{
    private static readonly SolidColorBrush AccentBrush = new(Color.Parse("#DE2910"));

    private static readonly Geometry HostMarkGeometry =
        Geometry.Parse("M6,6 H36 V21 L18,11 V44 H58 V58 H6 Z");

    private static readonly Geometry WedgeMarkGeometry =
        Geometry.Parse("M41,6 H58 V40 H22 V18 L41,28.5 Z");

    private static readonly Geometry WordmarkInkGeometry = Geometry.Parse(
        "F0 M4,4 H11 L25,22 V4 H31 V32 H24 L10,14 V32 H4 Z " +
        "M41,4 H68 V32 H41 Z M47,10 V26 H62 V10 Z " +
        "M78,4 H105 V32 H78 Z M84,10 V26 H99 V10 Z " +
        "M126,4 H133 L144,32 H137.5 L135,25 H124 L121.5,32 H115 Z M129.5,11.5 L126,20 H133 Z " +
        "M154,4 H180 V21 H172.5 L181,32 H173.8 L166,21 H160 V32 H154 Z M160,10 V15.5 H174 V10 Z " +
        "M191,4 H218 V32 H191 Z M197,10 V26 H212 V10 Z");

    private static readonly Geometry WordmarkAccentGeometry =
        Geometry.Parse("M92,20 H98.5 L107,32 H100.5 Z");

    public static readonly StyledProperty<BrandMarkVariant> VariantProperty =
        AvaloniaProperty.Register<NoqaroBrandMark, BrandMarkVariant>(nameof(Variant), BrandMarkVariant.Icon);

    public BrandMarkVariant Variant
    {
        get => GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    static NoqaroBrandMark()
    {
        VariantProperty.Changed.AddClassHandler<NoqaroBrandMark>((mark, _) => mark.RebuildVisual());
    }

    public NoqaroBrandMark()
    {
        IsHitTestVisible = false;
        RebuildVisual();
    }

    private void RebuildVisual()
    {
        var canvas = Variant switch
        {
            BrandMarkVariant.Wordmark => CreateWordmarkCanvas(),
            BrandMarkVariant.Lockup => CreateLockupCanvas(),
            _ => CreateIconCanvas(),
        };

        Content = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = canvas,
        };
    }

    private static Canvas CreateIconCanvas()
    {
        var canvas = new Canvas { Width = 64, Height = 64 };
        canvas.Children.Add(CreateInkPath(HostMarkGeometry));
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = WedgeMarkGeometry, Fill = AccentBrush });
        return canvas;
    }

    private static Canvas CreateWordmarkCanvas()
    {
        var canvas = new Canvas { Width = 222, Height = 36 };
        canvas.Children.Add(CreateInkPath(WordmarkInkGeometry));
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = WordmarkAccentGeometry, Fill = AccentBrush });
        return canvas;
    }

    private static Canvas CreateLockupCanvas()
    {
        var canvas = new Canvas { Width = 290, Height = 48 };

        var iconGroup = CreateIconCanvas();
        iconGroup.RenderTransformOrigin = RelativePoint.TopLeft;
        iconGroup.RenderTransform = new TransformGroup
        {
            Children =
            {
                new ScaleTransform(0.625, 0.625),
                new TranslateTransform(2, 4),
            },
        };

        var wordmarkGroup = CreateWordmarkCanvas();
        Canvas.SetLeft(wordmarkGroup, 56);
        Canvas.SetTop(wordmarkGroup, 6);

        canvas.Children.Add(iconGroup);
        canvas.Children.Add(wordmarkGroup);
        return canvas;
    }

    private static Avalonia.Controls.Shapes.Path CreateInkPath(Geometry geometry)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = geometry };
        path[!Shape.FillProperty] = new DynamicResourceExtension("JewelTextNormalBrush");
        return path;
    }
}
