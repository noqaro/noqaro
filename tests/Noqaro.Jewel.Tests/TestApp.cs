using Avalonia;
using Noqaro.Jewel.Themes;

namespace Noqaro.Jewel.Tests;

public sealed class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new JewelTheme());
        Styles.Add(new JewelTreeDataGridTheme());
    }
}
