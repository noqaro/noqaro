using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls;

/// <summary>Filterable item selection and action popup control.</summary>
[TemplatePart("PART_FilterBox", typeof(TextBox))]
[TemplatePart("PART_ItemsList", typeof(ListBox))]
public class QuickPick : TemplatedControl
{
    private const int AutoFilterThreshold = 6;

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<QuickPick, string?>(nameof(Title));

    public static readonly StyledProperty<string?> SubtitleProperty =
        AvaloniaProperty.Register<QuickPick, string?>(nameof(Subtitle));

    public static readonly StyledProperty<string?> SearchPlaceholderProperty =
        AvaloniaProperty.Register<QuickPick, string?>(nameof(SearchPlaceholder));

    public static readonly StyledProperty<string?> AdTextProperty =
        AvaloniaProperty.Register<QuickPick, string?>(nameof(AdText));

    public static readonly StyledProperty<QuickPickFilterMode> FilterModeProperty =
        AvaloniaProperty.Register<QuickPick, QuickPickFilterMode>(nameof(FilterMode), QuickPickFilterMode.Auto);

    public static readonly StyledProperty<string> SearchTextProperty =
        AvaloniaProperty.Register<QuickPick, string>(nameof(SearchText), string.Empty, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<QuickPickDisplayEntry?> SelectedEntryProperty =
        AvaloniaProperty.Register<QuickPick, QuickPickDisplayEntry?>(nameof(SelectedEntry), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string?> FeedbackMessageProperty =
        AvaloniaProperty.Register<QuickPick, string?>(nameof(FeedbackMessage));

    public static readonly StyledProperty<BannerSeverity> FeedbackSeverityProperty =
        AvaloniaProperty.Register<QuickPick, BannerSeverity>(nameof(FeedbackSeverity), BannerSeverity.Warning);

    public static readonly DirectProperty<QuickPick, bool> HasFeedbackProperty =
        AvaloniaProperty.RegisterDirect<QuickPick, bool>(nameof(HasFeedback), o => o.HasFeedback);

    public static readonly DirectProperty<QuickPick, bool> IsFilterVisibleProperty =
        AvaloniaProperty.RegisterDirect<QuickPick, bool>(nameof(IsFilterVisible), o => o.IsFilterVisible);

    public static readonly DirectProperty<QuickPick, bool> ShowCenteredTitleProperty =
        AvaloniaProperty.RegisterDirect<QuickPick, bool>(nameof(ShowCenteredTitle), o => o.ShowCenteredTitle);

    public static readonly DirectProperty<QuickPick, bool> ShowSplitHeaderProperty =
        AvaloniaProperty.RegisterDirect<QuickPick, bool>(nameof(ShowSplitHeader), o => o.ShowSplitHeader);

    private readonly List<QuickPickItemBase> _allItems = [];
    private TextBox? _filterBox;
    private ListBox? _itemsList;
    private CancellationTokenSource? _selectionCts;
    private bool _hasFeedback;
    private bool _isFilterVisible;
    private bool _showCenteredTitle;
    private bool _showSplitHeader;
    private bool _isProcessing;

    static QuickPick()
    {
        TitleProperty.Changed.AddClassHandler<QuickPick>((qp, _) => qp.SyncChromeVisibility());
        SubtitleProperty.Changed.AddClassHandler<QuickPick>((qp, _) => qp.SyncChromeVisibility());
        FilterModeProperty.Changed.AddClassHandler<QuickPick>((qp, _) => qp.SyncChromeVisibility());
        SearchTextProperty.Changed.AddClassHandler<QuickPick>((qp, _) => qp.ApplyFilter());
        FeedbackMessageProperty.Changed.AddClassHandler<QuickPick>((qp, e) =>
            qp.HasFeedback = !string.IsNullOrWhiteSpace(e.GetNewValue<string?>()));
    }

    public QuickPick()
    {
        Focusable = true;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(QuickPick);

    public ObservableCollection<QuickPickDisplayEntry> DisplayEntries { get; } = [];

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string? SearchPlaceholder
    {
        get => GetValue(SearchPlaceholderProperty);
        set => SetValue(SearchPlaceholderProperty, value);
    }

    public string? AdText
    {
        get => GetValue(AdTextProperty);
        set => SetValue(AdTextProperty, value);
    }

    public QuickPickFilterMode FilterMode
    {
        get => GetValue(FilterModeProperty);
        set => SetValue(FilterModeProperty, value);
    }

    public string SearchText
    {
        get => GetValue(SearchTextProperty);
        set => SetValue(SearchTextProperty, value);
    }

    public QuickPickDisplayEntry? SelectedEntry
    {
        get => GetValue(SelectedEntryProperty);
        set => SetValue(SelectedEntryProperty, value);
    }

    public QuickPickItemBase? SelectedItem =>
        SelectedEntry is QuickPickItemEntry entry ? entry.Item : null;

    public string? FeedbackMessage
    {
        get => GetValue(FeedbackMessageProperty);
        set => SetValue(FeedbackMessageProperty, value);
    }

    public BannerSeverity FeedbackSeverity
    {
        get => GetValue(FeedbackSeverityProperty);
        set => SetValue(FeedbackSeverityProperty, value);
    }

    public bool HasFeedback
    {
        get => _hasFeedback;
        private set => SetAndRaise(HasFeedbackProperty, ref _hasFeedback, value);
    }

    public bool IsFilterVisible
    {
        get => _isFilterVisible;
        private set => SetAndRaise(IsFilterVisibleProperty, ref _isFilterVisible, value);
    }

    public bool ShowCenteredTitle
    {
        get => _showCenteredTitle;
        private set => SetAndRaise(ShowCenteredTitleProperty, ref _showCenteredTitle, value);
    }

    public bool ShowSplitHeader
    {
        get => _showSplitHeader;
        private set => SetAndRaise(ShowSplitHeaderProperty, ref _showSplitHeader, value);
    }

    internal Func<QuickPickItemBase, CancellationToken, ValueTask<QuickPickFeedback?>>? AsyncSelectionHandler { get; set; }

    /// <summary>Raised when the user selects an item or dismisses the quick pick (<see langword="null"/>).</summary>
    public event EventHandler<QuickPickItemBase?>? Completed;

    /// <summary>
    /// Displays a draggable, light-dismiss <see cref="QuickPick"/> in a <see cref="PopupWindow"/> centered over the owner window.
    /// Returns the chosen <see cref="QuickPickItem{T}"/>, or <see langword="null"/> if dismissed.
    /// </summary>
    public static async Task<QuickPickItem<T>?> ShowAsync<T>(
        IReadOnlyList<QuickPickItem<T>> items,
        Visual? owner = null,
        QuickPickOptions<T>? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new QuickPickOptions<T>();

        var picker = new QuickPick
        {
            Width = options.Width,
            Title = options.Title,
            Subtitle = options.Subtitle,
            SearchPlaceholder = options.SearchPlaceholder,
            AdText = options.AdText,
            FilterMode = options.FilterMode,
        };
        picker.SetItems(items, options.InitialSelection);
        picker.SetFeedback(options.InitialFeedback);

        if (options.OnSelectAsync is { } onSelect)
        {
            picker.AsyncSelectionHandler = (item, ct) =>
                item is QuickPickItem<T> typed
                    ? onSelect(typed, ct)
                    : ValueTask.FromResult<QuickPickFeedback?>(null);
        }

        var popup = new PopupWindow
        {
            Content = picker,
            CanDragMove = true,
            CloseOnDeactivated = true,
            CloseOnEscape = true,
        };

        picker.Completed += (_, item) => popup.Complete(item);

        using var reg = cancellationToken.Register(() =>
            Dispatcher.UIThread.Post(popup.Dismiss));

        popup.ShowOwned(owner, groupKey: "quick-pick");
        var result = await popup.CompletionTask;
        return result as QuickPickItem<T>;
    }

    public void SetItems(IEnumerable<QuickPickItemBase> items, QuickPickItemBase? initialSelection = null)
    {
        _allItems.Clear();
        _allItems.AddRange(items);
        SyncChromeVisibility();
        ApplyFilter(initialSelection);
    }

    public void SetFeedback(QuickPickFeedback? feedback)
    {
        if (feedback is null)
        {
            FeedbackMessage = null;
            return;
        }

        FeedbackSeverity = feedback.Severity;
        FeedbackMessage = feedback.Message;
    }

    public void MoveSelection(int delta)
    {
        var count = DisplayEntries.Count;
        if (count == 0)
        {
            SelectedEntry = null;
            return;
        }

        var start = SelectedEntry is not null ? DisplayEntries.IndexOf(SelectedEntry) : (delta > 0 ? -1 : count);
        for (var step = 1; step <= count; step++)
        {
            var index = ((start + delta * step) % count + count) % count;
            if (DisplayEntries[index].IsSelectable)
            {
                SelectedEntry = DisplayEntries[index];
                ScrollSelectedIntoView();
                return;
            }
        }

        SelectedEntry = null;
    }

    public void Cancel()
    {
        CancelInFlight();
        Completed?.Invoke(this, null);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_itemsList is not null)
        {
            _itemsList.RemoveHandler(PointerReleasedEvent, OnListPointerReleased);
        }

        base.OnApplyTemplate(e);
        _filterBox = e.NameScope.Find<TextBox>("PART_FilterBox");
        _itemsList = e.NameScope.Find<ListBox>("PART_ItemsList");

        if (_itemsList is not null)
        {
            _itemsList.AddHandler(PointerReleasedEvent, OnListPointerReleased, RoutingStrategies.Bubble);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(FocusInputOrSelf, DispatcherPriority.Input);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelInFlight();
        base.OnDetachedFromVisualTree(e);
    }

    internal async ValueTask ConfirmItemAsync(QuickPickItemBase? item)
    {
        if (item is null || !item.IsEnabled || _isProcessing)
        {
            return;
        }

        if (AsyncSelectionHandler is null)
        {
            Completed?.Invoke(this, item);
            return;
        }

        _isProcessing = true;
        CancelInFlight();
        _selectionCts = new CancellationTokenSource();
        var ct = _selectionCts.Token;

        try
        {
            var feedback = await AsyncSelectionHandler(item, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (feedback is null)
            {
                Completed?.Invoke(this, item);
                return;
            }

            SetFeedback(feedback);
            if (feedback.RemoveSelectedItem)
            {
                _allItems.Remove(item);
                SyncChromeVisibility();
                ApplyFilter();
            }

            FocusInputOrSelf();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            _isProcessing = false;
        }
    }

    private void FocusInputOrSelf()
    {
        if (IsFilterVisible && _filterBox is not null)
        {
            _filterBox.Focus();
        }
        else
        {
            Focus();
        }
    }

    private void SyncChromeVisibility()
    {
        var showFilter = FilterMode switch
        {
            QuickPickFilterMode.Always => true,
            QuickPickFilterMode.Never => false,
            _ => _allItems.Count > AutoFilterThreshold,
        };

        var hasTitle = !string.IsNullOrWhiteSpace(Title);
        var hasSubtitle = !string.IsNullOrWhiteSpace(Subtitle);

        IsFilterVisible = showFilter;
        ShowCenteredTitle = hasTitle && !showFilter && !hasSubtitle;
        ShowSplitHeader = hasTitle && (showFilter || hasSubtitle);
    }

    private void ApplyFilter(QuickPickItemBase? preferredSelection = null)
    {
        var query = SearchText.Trim();
        var previous = preferredSelection ?? SelectedItem;

        var matched = new List<QuickPickItemBase>(_allItems.Count);
        var anyIcon = false;

        foreach (var item in _allItems)
        {
            if (query.Length == 0 ||
                item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                (item.Detail is not null && item.Detail.Contains(query, StringComparison.CurrentCultureIgnoreCase)) ||
                (item.Group is not null && item.Group.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            {
                matched.Add(item);
                if (item.HasAnyIcon)
                {
                    anyIcon = true;
                }
            }
        }

        DisplayEntries.Clear();
        string? lastGroup = null;
        QuickPickItemEntry? preferredEntry = null;
        QuickPickItemEntry? firstEnabled = null;

        foreach (var item in matched)
        {
            if (!string.IsNullOrWhiteSpace(item.Group) &&
                !string.Equals(item.Group, lastGroup, StringComparison.Ordinal))
            {
                DisplayEntries.Add(new QuickPickGroupHeaderEntry(item.Group, ShowTopSeparator: lastGroup is not null));
                lastGroup = item.Group;
            }

            var entry = new QuickPickItemEntry(item, ReserveIconSlot: anyIcon);
            DisplayEntries.Add(entry);

            if (item.IsEnabled)
            {
                firstEnabled ??= entry;
                if (ReferenceEquals(item, previous))
                {
                    preferredEntry = entry;
                }
            }
        }

        SelectedEntry = preferredEntry ?? firstEnabled;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                _ = ConfirmItemAsync(SelectedItem);
                break;
            case Key.Escape:
                e.Handled = true;
                Cancel();
                break;
        }
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (e.Source is Control control &&
            control.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: QuickPickItemEntry entry } &&
            entry.IsSelectable)
        {
            e.Handled = true;
            SelectedEntry = entry;
            _ = ConfirmItemAsync(entry.Item);
        }
    }

    private void ScrollSelectedIntoView()
    {
        if (SelectedEntry is not null)
        {
            _itemsList?.ScrollIntoView(SelectedEntry);
        }
    }

    private void CancelInFlight()
    {
        if (_selectionCts is not null)
        {
            _selectionCts.Cancel();
            _selectionCts.Dispose();
            _selectionCts = null;
        }
    }
}
