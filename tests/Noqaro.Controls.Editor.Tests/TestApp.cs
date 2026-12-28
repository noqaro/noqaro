using Avalonia;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Jewel.Themes;

namespace Noqaro.Controls.Editor.Tests;

public sealed class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new JewelTheme());
        Styles.Add(new EditorTheme());
    }
}
