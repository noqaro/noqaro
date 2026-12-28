using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Themes;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class KbdTests
{
    [Fact]
    public void Formatter_Parses_Primary_Combo_And_Chord_Across_Platforms()
    {
        var winCombo = KeyGestureFormatter.Parse("Primary+Shift+p", KbdDisplayStyle.Auto, isMacOs: false);
        Assert.Single(winCombo);
        Assert.Equal(["Ctrl", "Shift", "P"], winCombo[0].Keys);
        Assert.Equal("Control + Shift + P", winCombo[0].AccessibleName);

        var macCombo = KeyGestureFormatter.Parse("Primary+Shift+p", KbdDisplayStyle.Auto, isMacOs: true);
        Assert.Single(macCombo);
        Assert.Equal(["⌘", "⇧", "P"], macCombo[0].Keys);
        Assert.Equal("Command + Shift + P", macCombo[0].AccessibleName);

        var chord = KeyGestureFormatter.Parse("Primary+K, Primary+S", KbdDisplayStyle.Text, isMacOs: false);
        Assert.Equal(2, chord.Count);
        Assert.Equal(["Ctrl", "K"], chord[0].Keys);
        Assert.Equal(["Ctrl", "S"], chord[1].Keys);
        Assert.Equal("Control + K, Control + S", KeyGestureFormatter.BuildAccessibleName(chord));
    }

    [Fact]
    public void Formatter_Handles_Literal_Plus_Comma_And_KeyGesture()
    {
        var plusCombo = KeyGestureFormatter.Parse("Ctrl++", KbdDisplayStyle.Text, isMacOs: false);
        Assert.Single(plusCombo);
        Assert.Equal(["Ctrl", "+"], plusCombo[0].Keys);

        var commaCombo = KeyGestureFormatter.Parse("Ctrl+,", KbdDisplayStyle.Text, isMacOs: false);
        Assert.Single(commaCombo);
        Assert.Equal(["Ctrl", ","], commaCombo[0].Keys);

        var standalonePlus = KeyGestureFormatter.Parse("+", KbdDisplayStyle.Text, isMacOs: false);
        Assert.Equal(["+"], Assert.Single(standalonePlus).Keys);

        var standaloneComma = KeyGestureFormatter.Parse(",", KbdDisplayStyle.Text, isMacOs: false);
        Assert.Equal([","], Assert.Single(standaloneComma).Keys);

        var gesture = new KeyGesture(Key.D1, KeyModifiers.Control | KeyModifiers.Shift);
        var formatted = KeyGestureFormatter.Format(gesture, KbdDisplayStyle.Symbols, isMacOs: true);
        Assert.Single(formatted);
        Assert.Equal(["⌃", "⇧", "1"], formatted[0].Keys);

        Assert.Empty(KeyGestureFormatter.Parse("   "));
        Assert.Empty(KeyGestureFormatter.Format(null));
    }

    [AvaloniaFact]
    public void Kbd_MeasuresOwnerDrawnKeyCaps_Separators_And_Updates_Accessibility_With_ZeroVisualChildren()
    {
        var kbd = new Kbd
        {
            Keys = "Ctrl+Shift+P",
            DisplayStyle = KbdDisplayStyle.Text,
            ShowSeparator = true,
        };

        var win = new Window { Content = kbd, Width = 320, Height = 120 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.False(kbd.Focusable);
        Assert.False(kbd.IsHitTestVisible);
        Assert.True(kbd.IsVisible);
        Assert.Empty(kbd.GetVisualChildren());
        Assert.True(kbd.Bounds.Width > 60);
        Assert.True(kbd.Bounds.Height >= kbd.KeyMinHeight);
        Assert.Equal("Control + Shift + P", AutomationProperties.GetName(kbd));

        var threeKeyWidthWithSeparator = kbd.Bounds.Width;

        kbd.ShowSeparator = false;
        Dispatcher.UIThread.RunJobs();
        Assert.True(kbd.Bounds.Width < threeKeyWidthWithSeparator);

        kbd.Gesture = new KeyGesture(Key.Escape);
        Dispatcher.UIThread.RunJobs();
        Assert.True(kbd.Bounds.Width < threeKeyWidthWithSeparator);
        Assert.Equal("Escape", AutomationProperties.GetName(kbd));

        kbd.Gesture = null;
        kbd.Keys = null;
        Dispatcher.UIThread.RunJobs();
        Assert.False(kbd.IsVisible);

        win.Close();
    }

    [AvaloniaFact]
    public void Kbd_Resolves_Theme_Tokens_And_Adapts_To_Dark_Scope()
    {
        var host = new Border();
        var lightBg = Assert.IsAssignableFrom<ISolidColorBrush>(host.TryFindJewelBrush("JewelKbdBackgroundBrush", ThemeVariant.Light));
        var darkBg = Assert.IsAssignableFrom<ISolidColorBrush>(host.TryFindJewelBrush("JewelKbdBackgroundBrush", ThemeVariant.Dark));
        Assert.NotEqual(lightBg.Color, darkBg.Color);

        var kbd = new Kbd { Keys = "Esc" };
        var scope = new ThemeVariantScope
        {
            RequestedThemeVariant = ThemeVariant.Dark,
            Child = kbd,
        };

        var win = new Window { Content = scope, Width = 240, Height = 100 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var resolvedBg = Assert.IsAssignableFrom<ISolidColorBrush>(kbd.Background);
        Assert.Equal(darkBg.Color, resolvedBg.Color);

        win.Close();
    }

    [AvaloniaFact]
    public void EmptyState_Renders_Kbd_For_ShortcutHint()
    {
        var empty = new EmptyState
        {
            Text = "No items",
            ActionText = "Create",
            ShortcutHint = "Ctrl+N",
        };

        var win = new Window { Content = empty, Width = 400, Height = 240 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var kbd = empty.GetVisualDescendants().OfType<Kbd>().Single();
        Assert.True(kbd.IsVisible);
        Assert.Equal("Ctrl+N", kbd.Keys);

        win.Close();
    }
}
