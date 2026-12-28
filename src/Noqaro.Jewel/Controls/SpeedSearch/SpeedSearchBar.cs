using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_Border", typeof(JewelBorder))]
[TemplatePart("PART_QueryText", typeof(TextBlock))]
[PseudoClasses(":no-match")]
public class SpeedSearchBar : TemplatedControl
{
    public static readonly StyledProperty<string?> SearchTextProperty =
        AvaloniaProperty.Register<SpeedSearchBar, string?>(nameof(SearchText));

    public static readonly StyledProperty<bool> HasMatchProperty =
        AvaloniaProperty.Register<SpeedSearchBar, bool>(nameof(HasMatch), defaultValue: true);

    static SpeedSearchBar()
    {
        HasMatchProperty.Changed.AddClassHandler<SpeedSearchBar>((bar, _) => bar.UpdateMatchState());
    }

    public SpeedSearchBar()
    {
        Focusable = false;
        UpdateMatchState();
    }

    public string? SearchText
    {
        get => GetValue(SearchTextProperty);
        set => SetValue(SearchTextProperty, value);
    }

    public bool HasMatch
    {
        get => GetValue(HasMatchProperty);
        set => SetValue(HasMatchProperty, value);
    }

    private void UpdateMatchState()
    {
        PseudoClasses.Set(":no-match", !HasMatch);
    }
}
