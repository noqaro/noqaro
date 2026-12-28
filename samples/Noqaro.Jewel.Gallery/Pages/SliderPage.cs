using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class SliderPage : GalleryPageView
{
    public SliderPage()
        : base(
            "Slider",
            "Inputs & Selection",
            "水平与垂直数值滑块，支持刻度线与步进吸附。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var readout = new TextBlock { Text = "65%", Classes = { "code", "info" } };
        var smooth = new Slider { Minimum = 0, Maximum = 100, Value = 65, Width = 240 };
        smooth.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                readout.Text = $"{smooth.Value:0}%";
            }
        };

        var snapped = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = 50,
            TickFrequency = 25,
            IsSnapToTickEnabled = true,
            TickPlacement = TickPlacement.BottomRight,
            Width = 240,
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("水平滑块", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("连续", smooth),
                GallerySectionHelper.Labeled("刻度吸附", snapped),
                GallerySectionHelper.Labeled("禁用", new Slider { Minimum = 0, Maximum = 100, Value = 40, IsEnabled = false, Width = 180 })), readout),
            GallerySectionHelper.Section("垂直滑块", new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = 0,
                Maximum = 100,
                Value = 70,
                TickFrequency = 20,
                TickPlacement = TickPlacement.BottomRight,
                Height = 120,
            }));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <Slider Minimum="8" Maximum="32" Value="{Binding FontSize}" />

        <Slider Minimum="0" Maximum="100"
                TickFrequency="20"
                IsSnapToTickEnabled="True"
                TickPlacement="BottomRight" />
        ```
        """;
}
