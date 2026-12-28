using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Noqaro.Jewel;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Built-in find and replace bar for <see cref="EditorView"/>.
/// </summary>
public sealed class EditorSearchHeaderBar : TemplatedControl
{
    private EditorSession? _session;
    private IDisposable? _sessionSubscription;
    private IDisposable? _cultureSubscription;
    private bool _syncingUi;

    private IconActionButton? _expandButton;
    private TextBox? _searchBox;
    private ToggleIconActionButton? _matchCaseToggle;
    private ToggleIconActionButton? _wholeWordToggle;
    private ToggleIconActionButton? _regexToggle;
    private ToggleIconActionButton? _inSelectionToggle;
    private TextBlock? _matchCountText;
    private IconActionButton? _prevButton;
    private IconActionButton? _nextButton;
    private IconActionButton? _closeButton;
    private Grid? _replaceRow;
    private TextBox? _replaceBox;
    private ToggleIconActionButton? _preserveCaseToggle;
    private Button? _replaceOneButton;
    private Button? _replaceAllButton;

    public EditorSearchHeaderBar()
    {
        IsVisible = false;
    }

    internal void BindSession(EditorSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (ReferenceEquals(_session, session) && _sessionSubscription is not null)
            return;

        _sessionSubscription?.Dispose();
        _session = session;
        _sessionSubscription = _session.State.Subscribe(SyncFromState);
        SyncFromState(_session.Current);
    }

    internal void FocusSearchInput()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_searchBox is not null && IsVisible)
            {
                _searchBox.Focus();
                _searchBox.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        UnwireControls();

        _expandButton = e.NameScope.Find<IconActionButton>("PART_ExpandButton");
        _searchBox = e.NameScope.Find<TextBox>("PART_SearchBox");
        _matchCaseToggle = e.NameScope.Find<ToggleIconActionButton>("PART_MatchCaseToggle");
        _wholeWordToggle = e.NameScope.Find<ToggleIconActionButton>("PART_WholeWordToggle");
        _regexToggle = e.NameScope.Find<ToggleIconActionButton>("PART_RegexToggle");
        _inSelectionToggle = e.NameScope.Find<ToggleIconActionButton>("PART_InSelectionToggle");
        _matchCountText = e.NameScope.Find<TextBlock>("PART_MatchCountText");
        _prevButton = e.NameScope.Find<IconActionButton>("PART_PrevButton");
        _nextButton = e.NameScope.Find<IconActionButton>("PART_NextButton");
        _closeButton = e.NameScope.Find<IconActionButton>("PART_CloseButton");
        _replaceRow = e.NameScope.Find<Grid>("PART_ReplaceRow");
        _replaceBox = e.NameScope.Find<TextBox>("PART_ReplaceBox");
        _preserveCaseToggle = e.NameScope.Find<ToggleIconActionButton>("PART_PreserveCaseToggle");
        _replaceOneButton = e.NameScope.Find<Button>("PART_ReplaceOneButton");
        _replaceAllButton = e.NameScope.Find<Button>("PART_ReplaceAllButton");

        WireControls();
        ApplyLocalization();
        if (_session is not null)
            SyncFromState(_session.Current);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _cultureSubscription?.Dispose();
        _cultureSubscription = EditorLocalization.CultureChanges.Subscribe(_ => ApplyLocalization());
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _cultureSubscription?.Dispose();
        _cultureSubscription = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void WireControls()
    {
        if (_expandButton is not null) _expandButton.Click += OnExpandClicked;
        if (_searchBox is not null)
        {
            _searchBox.PropertyChanged += OnSearchBoxPropertyChanged;
            _searchBox.KeyDown += OnSearchBoxKeyDown;
        }
        if (_replaceBox is not null)
        {
            _replaceBox.PropertyChanged += OnReplaceBoxPropertyChanged;
            _replaceBox.KeyDown += OnReplaceBoxKeyDown;
        }
        if (_matchCaseToggle is not null) _matchCaseToggle.Click += OnOptionsToggleClicked;
        if (_wholeWordToggle is not null) _wholeWordToggle.Click += OnOptionsToggleClicked;
        if (_regexToggle is not null) _regexToggle.Click += OnOptionsToggleClicked;
        if (_inSelectionToggle is not null) _inSelectionToggle.Click += OnOptionsToggleClicked;
        if (_preserveCaseToggle is not null) _preserveCaseToggle.Click += OnOptionsToggleClicked;
        if (_prevButton is not null) _prevButton.Click += OnPrevClicked;
        if (_nextButton is not null) _nextButton.Click += OnNextClicked;
        if (_closeButton is not null) _closeButton.Click += OnCloseClicked;
        if (_replaceOneButton is not null) _replaceOneButton.Click += OnReplaceOneClicked;
        if (_replaceAllButton is not null) _replaceAllButton.Click += OnReplaceAllClicked;
    }

    private void UnwireControls()
    {
        if (_expandButton is not null) _expandButton.Click -= OnExpandClicked;
        if (_searchBox is not null)
        {
            _searchBox.PropertyChanged -= OnSearchBoxPropertyChanged;
            _searchBox.KeyDown -= OnSearchBoxKeyDown;
        }
        if (_replaceBox is not null)
        {
            _replaceBox.PropertyChanged -= OnReplaceBoxPropertyChanged;
            _replaceBox.KeyDown -= OnReplaceBoxKeyDown;
        }
        if (_matchCaseToggle is not null) _matchCaseToggle.Click -= OnOptionsToggleClicked;
        if (_wholeWordToggle is not null) _wholeWordToggle.Click -= OnOptionsToggleClicked;
        if (_regexToggle is not null) _regexToggle.Click -= OnOptionsToggleClicked;
        if (_inSelectionToggle is not null) _inSelectionToggle.Click -= OnOptionsToggleClicked;
        if (_preserveCaseToggle is not null) _preserveCaseToggle.Click -= OnOptionsToggleClicked;
        if (_prevButton is not null) _prevButton.Click -= OnPrevClicked;
        if (_nextButton is not null) _nextButton.Click -= OnNextClicked;
        if (_closeButton is not null) _closeButton.Click -= OnCloseClicked;
        if (_replaceOneButton is not null) _replaceOneButton.Click -= OnReplaceOneClicked;
        if (_replaceAllButton is not null) _replaceAllButton.Click -= OnReplaceAllClicked;
    }

    private void ApplyLocalization()
    {
        if (_expandButton is not null) ToolTip.SetTip(_expandButton, EditorLocalization.SearchToggleReplaceTooltip);
        if (_searchBox is not null) _searchBox.PlaceholderText = EditorLocalization.SearchPlaceholder;
        if (_matchCaseToggle is not null) ToolTip.SetTip(_matchCaseToggle, EditorLocalization.SearchMatchCaseTooltip);
        if (_wholeWordToggle is not null) ToolTip.SetTip(_wholeWordToggle, EditorLocalization.SearchWholeWordTooltip);
        if (_regexToggle is not null) ToolTip.SetTip(_regexToggle, EditorLocalization.SearchRegexTooltip);
        if (_inSelectionToggle is not null) ToolTip.SetTip(_inSelectionToggle, EditorLocalization.SearchInSelectionTooltip);
        if (_prevButton is not null) ToolTip.SetTip(_prevButton, EditorLocalization.SearchPreviousTooltip);
        if (_nextButton is not null) ToolTip.SetTip(_nextButton, EditorLocalization.SearchNextTooltip);
        if (_closeButton is not null) ToolTip.SetTip(_closeButton, EditorLocalization.SearchCloseTooltip);
        if (_replaceBox is not null) _replaceBox.PlaceholderText = EditorLocalization.ReplacePlaceholder;
        if (_preserveCaseToggle is not null) ToolTip.SetTip(_preserveCaseToggle, EditorLocalization.ReplacePreserveCaseTooltip);
        if (_replaceOneButton is not null)
        {
            _replaceOneButton.Content = EditorLocalization.ReplaceOneButton;
            ToolTip.SetTip(_replaceOneButton, EditorLocalization.ReplaceOneTooltip);
        }
        if (_replaceAllButton is not null)
        {
            _replaceAllButton.Content = EditorLocalization.ReplaceAllButton;
            ToolTip.SetTip(_replaceAllButton, EditorLocalization.ReplaceAllTooltip);
        }

        if (_session is not null)
            SyncFromState(_session.Current);
    }

    private void SyncFromState(EditorSessionState state)
    {
        if (state.Search.Value is not SearchOpen open)
        {
            IsVisible = false;
            return;
        }

        IsVisible = true;
        _syncingUi = true;
        try
        {
            if (_searchBox is not null)
            {
                if (!string.Equals(_searchBox.Text ?? string.Empty, open.Query, StringComparison.Ordinal))
                    _searchBox.Text = open.Query;

                OutlineAssist.SetOutline(_searchBox, open.HasRegexError ? OutlineKind.Error : OutlineKind.None);
                OutlineAssist.SetValidationMessage(_searchBox, open.HasRegexError ? open.RegexError : null);
            }

            if (_replaceBox is not null && !string.Equals(_replaceBox.Text ?? string.Empty, open.Replacement, StringComparison.Ordinal))
                _replaceBox.Text = open.Replacement;

            if (_matchCaseToggle is not null) _matchCaseToggle.IsChecked = open.Options.MatchCase;
            if (_wholeWordToggle is not null) _wholeWordToggle.IsChecked = open.Options.WholeWord;
            if (_regexToggle is not null) _regexToggle.IsChecked = open.Options.UseRegex;
            if (_inSelectionToggle is not null) _inSelectionToggle.IsChecked = open.Options.SearchInSelection;
            if (_preserveCaseToggle is not null) _preserveCaseToggle.IsChecked = open.Options.PreserveCase;

            bool canReplace = !state.IsReadOnly;
            bool showReplace = open.IsReplaceExpanded && canReplace;
            if (_expandButton is not null)
            {
                _expandButton.IsEnabled = canReplace;
                _expandButton.Icon = showReplace
                    ? AllIconsKeys.General.ChevronDown
                    : AllIconsKeys.General.ChevronRight;
            }
            if (_replaceRow is not null)
                _replaceRow.IsVisible = showReplace;

            bool hasMatches = open.Matches.Length > 0;
            if (_prevButton is not null) _prevButton.IsEnabled = hasMatches;
            if (_nextButton is not null) _nextButton.IsEnabled = hasMatches;
            if (_replaceOneButton is not null) _replaceOneButton.IsEnabled = canReplace && hasMatches;
            if (_replaceAllButton is not null) _replaceAllButton.IsEnabled = canReplace && hasMatches;

            if (_matchCountText is not null)
            {
                if (open.HasRegexError)
                    _matchCountText.Text = EditorLocalization.SearchInvalidRegex;
                else if (string.IsNullOrEmpty(open.Query))
                    _matchCountText.Text = string.Empty;
                else if (open.Matches.IsEmpty)
                    _matchCountText.Text = EditorLocalization.SearchNoResults;
                else
                {
                    int activeOneBased = Math.Clamp(open.ActiveMatchIndex + 1, 1, open.Matches.Length);
                    string formatted = EditorLocalization.FormatSearchMatchCount(activeOneBased, open.Matches.Length);
                    _matchCountText.Text = open.IsLimitReached ? $"{formatted}+" : formatted;
                }
            }
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void OnExpandClicked(object? sender, RoutedEventArgs e)
    {
        if (_session?.Current.Search.Value is SearchOpen open)
            _session.SetSearchReplaceExpanded(!open.IsReplaceExpanded);
    }

    private void OnSearchBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (!_syncingUi && e.Property == TextBox.TextProperty && _session is not null)
            _session.SetSearchQuery((e.NewValue as string) ?? string.Empty);
    }

    private void OnReplaceBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (!_syncingUi && e.Property == TextBox.TextProperty && _session is not null)
            _session.SetSearchReplacement((e.NewValue as string) ?? string.Empty);
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_session is null)
            return;

        if (e.Key == Key.Escape)
        {
            _session.CloseSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _session.StepSearchMatch((e.KeyModifiers & KeyModifiers.Shift) != 0 ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.F && (e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            FocusSearchInput();
            e.Handled = true;
        }
        else if (e.Key == Key.H && (e.KeyModifiers & KeyModifiers.Control) != 0 && !_session.Current.IsReadOnly)
        {
            _session.SetSearchReplaceExpanded(true);
            _replaceBox?.Focus();
            e.Handled = true;
        }
    }

    private void OnReplaceBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_session is null)
            return;

        if (e.Key == Key.Escape)
        {
            _session.CloseSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0)
                _session.ReplaceAllMatches();
            else
                _session.ReplaceCurrentMatch();
            e.Handled = true;
        }
    }

    private void OnOptionsToggleClicked(object? sender, RoutedEventArgs e)
    {
        if (_syncingUi || _session is null)
            return;

        var nextOptions = new SearchOptions(
            MatchCase: _matchCaseToggle?.IsChecked == true,
            WholeWord: _wholeWordToggle?.IsChecked == true,
            UseRegex: _regexToggle?.IsChecked == true,
            PreserveCase: _preserveCaseToggle?.IsChecked == true,
            SearchInSelection: _inSelectionToggle?.IsChecked == true);
        _session.SetSearchOptions(nextOptions);
    }

    private void OnPrevClicked(object? sender, RoutedEventArgs e) => _session?.StepSearchMatch(-1);
    private void OnNextClicked(object? sender, RoutedEventArgs e) => _session?.StepSearchMatch(1);
    private void OnCloseClicked(object? sender, RoutedEventArgs e) => _session?.CloseSearch();
    private void OnReplaceOneClicked(object? sender, RoutedEventArgs e) => _session?.ReplaceCurrentMatch();
    private void OnReplaceAllClicked(object? sender, RoutedEventArgs e) => _session?.ReplaceAllMatches();
}
