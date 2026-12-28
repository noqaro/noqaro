using Avalonia.Controls;
using Avalonia.Controls.Primitives;

using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ProgressSpinnerPage : GalleryPageView
{
    public ProgressSpinnerPage()
        : base(
            "ProgressBar & Spinner",
            "Feedback & Content",
            "确定/不确定进度条与 8 辐条环形加载指示器。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 64, Width = 180 };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 64, Width = 260 };
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                bar.Value = slider.Value;
            }
        };

        var small = new CircularProgressSpinner { SizeVariant = SpinnerSize.Small };
        var big = new CircularProgressSpinner { SizeVariant = SpinnerSize.Big };
        var active = new CheckBox { Content = "IsActive", IsChecked = true };
        active.IsCheckedChanged += (_, _) =>
        {
            small.IsActive = active.IsChecked == true;
            big.IsActive = active.IsChecked == true;
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("ProgressBar", new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    GallerySectionHelper.Labeled("Determinate", bar),
                    slider,
                    GallerySectionHelper.Labeled("Indeterminate", new ProgressBar { IsIndeterminate = true, Width = 260 }),
                },
            }),
            GallerySectionHelper.Section("CircularProgressSpinner", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("Small (16px)", small),
                GallerySectionHelper.Labeled("Big (32px)", big),
                active)));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <ProgressBar Minimum="0" Maximum="100" Value="{Binding Percent}" />
        <ProgressBar IsIndeterminate="True" />

        <jewel:CircularProgressSpinner SizeVariant="Small" IsActive="{Binding IsBusy}" />
        ```
        """;
}
