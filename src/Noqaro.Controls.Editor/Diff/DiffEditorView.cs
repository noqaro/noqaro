using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Jewel.Controls;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Side-by-side and inline diff editor control.
/// </summary>
public sealed class DiffEditorView : TemplatedControl
{
    public static readonly StyledProperty<DiffSession> SessionProperty =
        AvaloniaProperty.Register<DiffEditorView, DiffSession>(
            nameof(Session),
            coerce: static (owner, value) => value ?? ((DiffEditorView)owner)._fallbackSession);

    public static readonly StyledProperty<EditorViewOptions> OptionsProperty =
        AvaloniaProperty.Register<DiffEditorView, EditorViewOptions>(
            nameof(Options),
            defaultValue: EditorViewOptions.Default,
            coerce: static (_, value) => value ?? EditorViewOptions.Default);

    private readonly DiffSession _fallbackSession = DiffSession.CreateEmpty();
    private IDisposable? _sessionSubscription;
    private IDisposable? _viewportSyncSubscription;
    private IDisposable? _cultureSubscription;
    private bool _syncingScroll;
    private bool _syncingToggles;

    private TextBlock? _summaryText;
    private IconActionButton? _prevHunkButton;
    private IconActionButton? _nextHunkButton;
    private IconActionButton? _revertHunkButton;
    private IconActionButton? _acceptHunkButton;
    private ToggleIconActionButton? _ignoreWhitespaceToggle;
    private ToggleIconActionButton? _sideBySideToggle;
    private ToggleIconActionButton? _inlineToggle;
    private Grid? _panesGrid;
    private EditorView? _originalEditor;
    private Border? _centerDivider;
    private EditorView? _modifiedEditor;

    public DiffEditorView()
    {
        SetCurrentValue(SessionProperty, _fallbackSession);
    }

    public DiffSession Session
    {
        get => GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    public EditorViewOptions Options
    {
        get => GetValue(OptionsProperty);
        set => SetValue(OptionsProperty, value);
    }

    public EditorView? OriginalEditor => _originalEditor;
    public EditorView? ModifiedEditor => _modifiedEditor;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        UnwireControls();

        _summaryText = e.NameScope.Find<TextBlock>("PART_SummaryText");
        _prevHunkButton = e.NameScope.Find<IconActionButton>("PART_PrevHunkButton");
        _nextHunkButton = e.NameScope.Find<IconActionButton>("PART_NextHunkButton");
        _revertHunkButton = e.NameScope.Find<IconActionButton>("PART_RevertHunkButton");
        _acceptHunkButton = e.NameScope.Find<IconActionButton>("PART_AcceptHunkButton");
        _ignoreWhitespaceToggle = e.NameScope.Find<ToggleIconActionButton>("PART_IgnoreWhitespaceToggle");
        _sideBySideToggle = e.NameScope.Find<ToggleIconActionButton>("PART_SideBySideToggle");
        _inlineToggle = e.NameScope.Find<ToggleIconActionButton>("PART_InlineToggle");
        _panesGrid = e.NameScope.Find<Grid>("PART_PanesGrid");
        _originalEditor = e.NameScope.Find<EditorView>("PART_OriginalEditor");
        _centerDivider = e.NameScope.Find<Border>("PART_CenterDivider");
        _modifiedEditor = e.NameScope.Find<EditorView>("PART_ModifiedEditor");

        WireControls();
        ApplyLocalization();
        BindEditorsAndSession(Session);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SessionProperty)
        {
            BindEditorsAndSession(Session);
        }
        else if (change.Property == OptionsProperty)
        {
            if (_originalEditor is not null)
                _originalEditor.Options = Options;
            if (_modifiedEditor is not null)
                _modifiedEditor.Options = Options;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        _cultureSubscription?.Dispose();
        _cultureSubscription = EditorLocalization.CultureChanges.Subscribe(_ => ApplyLocalization());
        SyncThemePaletteColors();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        _cultureSubscription?.Dispose();
        _cultureSubscription = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void WireControls()
    {
        if (_prevHunkButton is not null) _prevHunkButton.Click += OnPrevHunkClicked;
        if (_nextHunkButton is not null) _nextHunkButton.Click += OnNextHunkClicked;
        if (_revertHunkButton is not null) _revertHunkButton.Click += OnRevertHunkClicked;
        if (_acceptHunkButton is not null) _acceptHunkButton.Click += OnAcceptHunkClicked;
        if (_ignoreWhitespaceToggle is not null) _ignoreWhitespaceToggle.Click += OnIgnoreWhitespaceClicked;
        if (_sideBySideToggle is not null) _sideBySideToggle.Click += OnSideBySideClicked;
        if (_inlineToggle is not null) _inlineToggle.Click += OnInlineClicked;

        _viewportSyncSubscription?.Dispose();
        if (_originalEditor is not null && _modifiedEditor is not null)
        {
            var disp = new CompositeDisposable();
            disp.Add(_originalEditor.Viewport.Subscribe(m => SyncPaneScroll(fromOriginal: true, m)));
            disp.Add(_modifiedEditor.Viewport.Subscribe(m => SyncPaneScroll(fromOriginal: false, m)));
            _viewportSyncSubscription = disp;
        }
    }

    private void UnwireControls()
    {
        _viewportSyncSubscription?.Dispose();
        _viewportSyncSubscription = null;

        if (_prevHunkButton is not null) _prevHunkButton.Click -= OnPrevHunkClicked;
        if (_nextHunkButton is not null) _nextHunkButton.Click -= OnNextHunkClicked;
        if (_revertHunkButton is not null) _revertHunkButton.Click -= OnRevertHunkClicked;
        if (_acceptHunkButton is not null) _acceptHunkButton.Click -= OnAcceptHunkClicked;
        if (_ignoreWhitespaceToggle is not null) _ignoreWhitespaceToggle.Click -= OnIgnoreWhitespaceClicked;
        if (_sideBySideToggle is not null) _sideBySideToggle.Click -= OnSideBySideClicked;
        if (_inlineToggle is not null) _inlineToggle.Click -= OnInlineClicked;
    }

    private void BindEditorsAndSession(DiffSession session)
    {
        _sessionSubscription?.Dispose();

        if (_originalEditor is not null)
        {
            _originalEditor.Options = Options;
            _originalEditor.Session = session.OriginalSession;
        }

        if (_modifiedEditor is not null)
        {
            _modifiedEditor.Options = Options;
            _modifiedEditor.Session = session.ModifiedSession;
        }

        SyncThemePaletteColors();

        var disposables = new CompositeDisposable();
        disposables.Add(session.DiffResult.Subscribe(UpdateDiffSummary));
        disposables.Add(session.ViewMode.Subscribe(UpdateLayoutForMode));
        disposables.Add(session.IgnoreWhitespace.Subscribe(ignore =>
        {
            _syncingToggles = true;
            if (_ignoreWhitespaceToggle is not null)
                _ignoreWhitespaceToggle.IsChecked = ignore;
            _syncingToggles = false;
        }));
        _sessionSubscription = disposables;
    }

    private void SyncPaneScroll(bool fromOriginal, ViewportMetrics metrics)
    {
        if (_syncingScroll || Session.ViewMode.CurrentValue != DiffViewMode.SideBySide)
            return;

        EditorSurface? targetSurface = fromOriginal ? _modifiedEditor?.Surface : _originalEditor?.Surface;
        if (targetSurface is null)
            return;

        _syncingScroll = true;
        try
        {
            targetSurface.Offset = new Vector(metrics.HorizontalOffset, metrics.VerticalOffset);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private void UpdateLayoutForMode(DiffViewMode mode)
    {
        bool sideBySide = mode == DiffViewMode.SideBySide;

        _syncingToggles = true;
        if (_sideBySideToggle is not null) _sideBySideToggle.IsChecked = sideBySide;
        if (_inlineToggle is not null) _inlineToggle.IsChecked = !sideBySide;
        _syncingToggles = false;

        if (_originalEditor is not null) _originalEditor.IsVisible = sideBySide;
        if (_centerDivider is not null) _centerDivider.IsVisible = sideBySide;

        if (_panesGrid is not null && _panesGrid.ColumnDefinitions.Count == 3)
        {
            _panesGrid.ColumnDefinitions[0].Width = sideBySide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            _panesGrid.ColumnDefinitions[1].Width = sideBySide ? new GridLength(1, GridUnitType.Pixel) : new GridLength(0);
            _panesGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        }
    }

    private void UpdateDiffSummary(TextDiffResult result)
    {
        if (_summaryText is not null)
            _summaryText.Text = EditorLocalization.FormatDiffHunkSummary(result.Hunks.Length, result.AddedLineCount, result.DeletedLineCount);

        bool hasHunks = !result.Hunks.IsEmpty;
        if (_prevHunkButton is not null) _prevHunkButton.IsEnabled = hasHunks;
        if (_nextHunkButton is not null) _nextHunkButton.IsEnabled = hasHunks;
        if (_revertHunkButton is not null) _revertHunkButton.IsEnabled = hasHunks && !Session.ModifiedSession.IsReadOnly;
        if (_acceptHunkButton is not null) _acceptHunkButton.IsEnabled = hasHunks;
    }

    private void ApplyLocalization()
    {
        if (_prevHunkButton is not null) ToolTip.SetTip(_prevHunkButton, EditorLocalization.DiffPrevHunkTooltip);
        if (_nextHunkButton is not null) ToolTip.SetTip(_nextHunkButton, EditorLocalization.DiffNextHunkTooltip);
        if (_revertHunkButton is not null) ToolTip.SetTip(_revertHunkButton, EditorLocalization.DiffRevertHunkTooltip);
        if (_acceptHunkButton is not null) ToolTip.SetTip(_acceptHunkButton, EditorLocalization.DiffAcceptHunkTooltip);
        if (_ignoreWhitespaceToggle is not null) ToolTip.SetTip(_ignoreWhitespaceToggle, EditorLocalization.DiffIgnoreWhitespaceTooltip);
        if (_sideBySideToggle is not null) ToolTip.SetTip(_sideBySideToggle, EditorLocalization.DiffSideBySideTooltip);
        if (_inlineToggle is not null) ToolTip.SetTip(_inlineToggle, EditorLocalization.DiffInlineTooltip);
        UpdateDiffSummary(Session.DiffResult.CurrentValue);
    }

    private void SyncThemePaletteColors()
    {
        EditorPalette palette = EditorPalette.Resolve(this, ActualThemeVariant);
        if (palette.DiffAddedLineBackground is ISolidColorBrush added &&
            palette.DiffDeletedLineBackground is ISolidColorBrush deleted)
        {
            Session.SetThemeLineColors(added.Color, deleted.Color);
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => SyncThemePaletteColors();

    private void OnPrevHunkClicked(object? sender, RoutedEventArgs e)
    {
        if (Session.NavigatePreviousHunk())
            _modifiedEditor?.RevealPrimaryCaret();
    }

    private void OnNextHunkClicked(object? sender, RoutedEventArgs e)
    {
        if (Session.NavigateNextHunk())
            _modifiedEditor?.RevealPrimaryCaret();
    }

    private void OnRevertHunkClicked(object? sender, RoutedEventArgs e) => Session.RevertHunkAtCaret();
    private void OnAcceptHunkClicked(object? sender, RoutedEventArgs e) => Session.AcceptHunkAtCaret();

    private void OnIgnoreWhitespaceClicked(object? sender, RoutedEventArgs e)
    {
        if (!_syncingToggles)
            Session.SetIgnoreWhitespace(_ignoreWhitespaceToggle?.IsChecked == true);
    }

    private void OnSideBySideClicked(object? sender, RoutedEventArgs e)
    {
        if (!_syncingToggles)
            Session.SetViewMode(DiffViewMode.SideBySide);
        else if (_sideBySideToggle is not null)
            _sideBySideToggle.IsChecked = Session.ViewMode.CurrentValue == DiffViewMode.SideBySide;

        UpdateLayoutForMode(Session.ViewMode.CurrentValue);
    }

    private void OnInlineClicked(object? sender, RoutedEventArgs e)
    {
        if (!_syncingToggles)
            Session.SetViewMode(DiffViewMode.Inline);
        else if (_inlineToggle is not null)
            _inlineToggle.IsChecked = Session.ViewMode.CurrentValue == DiffViewMode.Inline;

        UpdateLayoutForMode(Session.ViewMode.CurrentValue);
    }
}
