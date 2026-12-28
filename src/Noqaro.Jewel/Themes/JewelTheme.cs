using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Themes;

public class JewelTheme : Styles
{
    static JewelTheme()
    {
        Control.RequestBringIntoViewEvent.AddClassHandler<OverlayPopupHost>(
            static (_, e) => e.Handled = true,
            RoutingStrategies.Bubble);

        PopupShadowCompensation.Register();
    }

    public JewelTheme(IServiceProvider? sp = null)
    {
        AvaloniaXamlLoader.Load(sp, this);
    }
}
