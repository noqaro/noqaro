using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Noqaro.Jewel.Icons;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_Border", typeof(JewelBorder))]
[TemplatePart("PART_LeadingIcon", typeof(Icon))]
[TemplatePart("PART_ContentPresenter", typeof(ContentPresenter))]
[TemplatePart("PART_DeleteButton", typeof(Button))]
public class Chip : Button
{
    public static readonly StyledProperty<IconKey?> LeadingIconProperty =
        AvaloniaProperty.Register<Chip, IconKey?>(nameof(LeadingIcon));

    public static readonly StyledProperty<bool> IsDeletableProperty =
        AvaloniaProperty.Register<Chip, bool>(nameof(IsDeletable));

    public static readonly RoutedEvent<RoutedEventArgs> DeletedEvent =
        RoutedEvent.Register<Chip, RoutedEventArgs>(nameof(Deleted), RoutingStrategies.Bubble);

    private Button? _deleteButton;

    protected override Type StyleKeyOverride => typeof(Chip);

    public event EventHandler<RoutedEventArgs>? Deleted
    {
        add => AddHandler(DeletedEvent, value);
        remove => RemoveHandler(DeletedEvent, value);
    }

    public IconKey? LeadingIcon
    {
        get => GetValue(LeadingIconProperty);
        set => SetValue(LeadingIconProperty, value);
    }

    public bool IsDeletable
    {
        get => GetValue(IsDeletableProperty);
        set => SetValue(IsDeletableProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_deleteButton is not null)
        {
            _deleteButton.Click -= OnDeleteClick;
        }

        base.OnApplyTemplate(e);
        _deleteButton = e.NameScope.Find<Button>("PART_DeleteButton");
        if (_deleteButton is not null)
        {
            _deleteButton.Click += OnDeleteClick;
        }
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RaiseEvent(new RoutedEventArgs(DeletedEvent, this));
    }
}
