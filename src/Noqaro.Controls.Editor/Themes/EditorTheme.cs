using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Noqaro.Controls.Editor.Themes;

/// <summary>
/// Theme resources and control templates for <see cref="EditorView"/>.
/// </summary>
public sealed class EditorTheme : Styles
{
    public EditorTheme(IServiceProvider? sp = null)
    {
        AvaloniaXamlLoader.Load(sp, this);
    }
}
