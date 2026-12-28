using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Noqaro.Jewel.Themes;

public sealed class JewelTreeDataGridTheme : Styles
{
    public JewelTreeDataGridTheme(IServiceProvider? sp = null)
    {
        AvaloniaXamlLoader.Load(sp, this);
    }
}
