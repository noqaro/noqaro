using Avalonia;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Workbench.Shell;

internal static class WorkbenchIcons
{
    public static readonly AttachedProperty<IconSource> SourceProperty =
        AvaloniaProperty.RegisterAttached<Icon, IconSource>(
            "Source",
            typeof(WorkbenchIcons));

    static WorkbenchIcons()
    {
        SourceProperty.Changed.AddClassHandler<Icon>((icon, _) => ConfigureIcon(icon, GetSource(icon)));
    }

    public static IconSource GetSource(Icon icon) => icon.GetValue(SourceProperty);
    public static void SetSource(Icon icon, IconSource value) => icon.SetValue(SourceProperty, value);

    internal static void ConfigureIcon(Icon target, IconSource source, IconSource fallback = default) =>
        target.Key = ResolveIconKey(source, fallback);

    internal static Icon CreateIcon(IconSource source, double size = 16, IconSource fallback = default) =>
        new()
        {
            IconSize = size,
            Key = ResolveIconKey(source, fallback)
        };

    internal static IconKey? ResolveIconKey(IconSource source, IconSource fallback = default)
    {
        var effective = source.Or(fallback);
        return effective switch
        {
            IntellijIcon ij when ij != 0 => AllIconsKeys.FromIndex((int)ij),
            SvgIcon svg => IconKey.FromSvg(svg.Svg, svg.DarkSvg),
            NoIcon or IntellijIcon or null => null
        };
    }
}
