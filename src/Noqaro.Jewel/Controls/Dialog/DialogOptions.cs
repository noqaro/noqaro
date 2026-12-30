using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Noqaro.Jewel.Controls;

public sealed class DialogOptions
{
    internal static DialogOptions Default { get; } = new();

    public string? Title { get; set; }
    public DialogButton Buttons { get; set; } = DialogButton.OKCancel;
    public DialogMode Mode { get; set; } = DialogMode.None;
    public DialogSizePreset SizePreset { get; set; } = DialogSizePreset.Auto;
    public double? Width { get; set; }
    public double? Height { get; set; }
    public double? MinWidth { get; set; }
    public double? MinHeight { get; set; }
    public bool? IsCloseButtonVisible { get; set; }
    public bool ShowInTaskbar { get; set; } = true;
    public bool CanResize { get; set; }
    public bool CanDragMove { get; set; } = true;
    public WindowStartupLocation StartupLocation { get; set; } = WindowStartupLocation.CenterOwner;
    public PixelPoint? Position { get; set; }
    public string? SingleInstanceKey { get; set; }
    public ICommand? HelpCommand { get; set; }
    public object? LeftFooterContent { get; set; }
    public object? TitleBarLeftContent { get; set; }
    public object? TitleBarRightContent { get; set; }
    public Color? TitleBarGradientStartColor { get; set; }
    public string? OkButtonText { get; set; }
    public string? CancelButtonText { get; set; }
    public string? ApplyButtonText { get; set; }
    public string? YesButtonText { get; set; }
    public string? NoButtonText { get; set; }
    public ScrollBarVisibility HorizontalScrollBarVisibility { get; set; } = ScrollBarVisibility.Disabled;
    public ScrollBarVisibility VerticalScrollBarVisibility { get; set; } = ScrollBarVisibility.Auto;
    public Thickness? Padding { get; set; }
    public bool AlwaysShowFooterBorder { get; set; }
    public Avalonia.Input.InputElement? InitialFocusTarget { get; set; }
    public string? StyleClass { get; set; }
}
