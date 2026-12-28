using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Content-free closable tab strip with overflow scrolling and optional trailing content.
/// </summary>
[TemplatePart("PART_TabScrollViewer", typeof(TabScrollViewer))]
[TemplatePart("PART_ItemsPresenter", typeof(ItemsPresenter))]
[PseudoClasses(":editor")]
public class ClosableTabStrip : TabStrip
{
    public static readonly StyledProperty<TabVariant> VariantProperty =
        AvaloniaProperty.Register<ClosableTabStrip, TabVariant>(nameof(Variant), TabVariant.Default);

    public static readonly StyledProperty<bool> ShowDividerProperty =
        AvaloniaProperty.Register<ClosableTabStrip, bool>(nameof(ShowDivider), defaultValue: true);

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<ClosableTabStrip, bool>(nameof(IsActive), defaultValue: true);

    public static readonly StyledProperty<object?> RightContentProperty =
        AvaloniaProperty.Register<ClosableTabStrip, object?>(nameof(RightContent));

    public static readonly RoutedEvent<TabClosingEventArgs> TabClosingEvent =
        RoutedEvent.Register<ClosableTabStrip, TabClosingEventArgs>(nameof(TabClosing), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<TabClosedEventArgs> TabClosedEvent =
        RoutedEvent.Register<ClosableTabStrip, TabClosedEventArgs>(nameof(TabClosed), RoutingStrategies.Bubble);

    static ClosableTabStrip()
    {
        VariantProperty.Changed.AddClassHandler<ClosableTabStrip>((x, _) => x.SyncContainers());
        IsActiveProperty.Changed.AddClassHandler<ClosableTabStrip>((x, _) => x.SyncContainers());
    }

    public ClosableTabStrip()
    {
        AddHandler(ClosableTabStripItem.ClosingEvent, OnItemClosing);
        AddHandler(ClosableTabStripItem.ClosedEvent, OnItemClosed);
        SyncContainers();
    }

    protected override Type StyleKeyOverride => typeof(ClosableTabStrip);

    public event EventHandler<TabClosingEventArgs>? TabClosing
    {
        add => AddHandler(TabClosingEvent, value);
        remove => RemoveHandler(TabClosingEvent, value);
    }

    public event EventHandler<TabClosedEventArgs>? TabClosed
    {
        add => AddHandler(TabClosedEvent, value);
        remove => RemoveHandler(TabClosedEvent, value);
    }

    public TabVariant Variant
    {
        get => GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public bool ShowDivider
    {
        get => GetValue(ShowDividerProperty);
        set => SetValue(ShowDividerProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new ClosableTabStripItem();

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) =>
        NeedsContainer<ClosableTabStripItem>(item, out recycleKey);

    protected override void PrepareContainerForItemOverride(Control element, object? item, int index)
    {
        base.PrepareContainerForItemOverride(element, item, index);
        if (element is ClosableTabStripItem tabItem)
        {
            tabItem.Variant = Variant;
            tabItem.IsActive = IsActive;
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        SyncContainers();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!ClosableTabBehavior.HandleKeyDown<ClosableTabStripItem>(this, e, static item => item.RequestClose()))
            base.OnKeyDown(e);
    }

    private void OnItemClosing(object? sender, TabClosingEventArgs e)
    {
        var closingItem = e.Source is ClosableTabStripItem item ? item.DataContext ?? item : e.Item;
        var args = new TabClosingEventArgs(TabClosingEvent, this, closingItem);
        RaiseEvent(args);
        if (args.Cancel)
            e.Cancel = true;
    }

    private void OnItemClosed(object? sender, RoutedEventArgs e)
    {
        object? closedItem = e.Source;
        if (e.Source is ClosableTabStripItem item)
        {
            closedItem = item.DataContext ?? item;
            if (ItemsSource is null && Items.Contains(item))
                Items.Remove(item);
        }

        RaiseEvent(new TabClosedEventArgs(TabClosedEvent, this, closedItem));
    }

    private void SyncContainers()
    {
        PseudoClasses.Set(":editor", Variant == TabVariant.Editor);
        foreach (var container in GetRealizedContainers())
        {
            if (container is ClosableTabStripItem tabItem)
            {
                tabItem.Variant = Variant;
                tabItem.IsActive = IsActive;
            }
        }
    }
}
