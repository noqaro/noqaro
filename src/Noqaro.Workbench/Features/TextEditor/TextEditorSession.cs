using System.Collections.Immutable;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Controls.Editor;
using Noqaro.Extensibility;
using Noqaro.Jewel;
using Noqaro.Text;
using Noqaro.Text.IO;
using R3;

namespace Noqaro.Workbench.Features.TextEditor;

public sealed record TextEncodingMenuItem(
    string DisplayName,
    ICommand Command,
    TextEncodingOption Option);

public sealed partial class TextEditorSession : ObservableObject, IEditorSession
{
    private readonly TextDocument _document;
    private readonly IEditorContext _context;
    private readonly TextEncodingPreferenceStore _encodingPreferences;
    private readonly IDialogs _dialogs;
    private readonly INotifications _notifications;
    private readonly ILocalization _localization;
    private readonly ISettings? _settings;
    private readonly Subject<Unit> _focusRequested = new();
    private readonly Subject<Unit> _goToLineOpened = new();
    private readonly CompositeDisposable _subscriptions = new();

    private bool _suppressGoToLineFeedback;
    private bool _mixedBannerDismissed;
    private EditorWrapMode? _wrapModeOverride;
    private bool _disposed;

    public TextEditorSession(
        TextDocument document,
        IEditorContext context,
        TextEncodingPreferenceStore encodingPreferences,
        IDialogs dialogs,
        INotifications notifications,
        ILocalization localization,
        ISettings? settings = null)
    {
        _document = document;
        _context = context;
        _encodingPreferences = encodingPreferences;
        _dialogs = dialogs;
        _notifications = notifications;
        _localization = localization;
        _settings = settings;

        ReopenEncodingItems = [.. TextEncodingCatalog.CommonOptions.Select(opt => new TextEncodingMenuItem(opt.DisplayName, ReopenWithEncodingCommand, opt))];
        SaveEncodingItems = [.. TextEncodingCatalog.CommonOptions.Select(opt => new TextEncodingMenuItem(opt.DisplayName, SaveWithEncodingCommand, opt))];

        EditorSession = _document.AttachViewport();
        EditorSession.IsReadOnly = _document.IsReadOnly.CurrentValue;

        _subscriptions.Add(EditorSession.State.Subscribe(OnEditorStateChanged));
        _subscriptions.Add(_document.IsReadOnly.Subscribe(ro =>
        {
            EditorSession.IsReadOnly = ro;
            PostToUi(NotifyEditorCommandsCanExecuteChanged);
        }));
        _subscriptions.Add(_document.CanUndo.Skip(1).Subscribe(_ => PostToUi(UndoCommand.NotifyCanExecuteChanged)));
        _subscriptions.Add(_document.CanRedo.Skip(1).Subscribe(_ => PostToUi(RedoCommand.NotifyCanExecuteChanged)));
        _subscriptions.Add(_document.Indentation.Skip(1).Subscribe(_ => PostToUi(ApplyEditorSettings)));
        _subscriptions.Add(_document.EncodingName.Skip(1).Subscribe(_ => PostToUi(ProjectDocumentMetadata)));
        _subscriptions.Add(_document.HasBom.Skip(1).Subscribe(_ => PostToUi(ProjectDocumentMetadata)));
        _subscriptions.Add(_document.LineEnding.Skip(1).Subscribe(_ => PostToUi(ProjectDocumentMetadata)));
        _subscriptions.Add(_document.Resource.Skip(1).Subscribe(_ => PostToUi(ProjectDocumentMetadata)));
        _subscriptions.Add(_localization.Culture.Skip(1).Subscribe(_ => PostToUi(OnLocaleChanged)));

        if (_settings is not null)
        {
            ObserveSetting(_settings.Observe(TextEditorSettings.FontSize));
            ObserveSetting(_settings.Observe(TextEditorSettings.LineHeight));
            ObserveSetting(_settings.Observe(TextEditorSettings.LineNumbers));
            ObserveSetting(_settings.Observe(TextEditorSettings.ShowIndentGuides));
            ObserveSetting(_settings.Observe(TextEditorSettings.ShowWhitespace));
            ObserveSetting(_settings.Observe(TextEditorSettings.HighlightActiveLine));
            ObserveSetting(_settings.Observe(TextEditorSettings.AutoClosePairs));
            _subscriptions.Add(_settings.Observe(TextEditorSettings.WordWrap).Skip(1).Subscribe(_ =>
                PostToUi(() =>
                {
                    _wrapModeOverride = null;
                    ApplyEditorSettings();
                })));
            ObserveSetting(_settings.Observe(TextEditorSettings.WordWrapColumn));
        }

        ApplyEditorSettings();
        ProjectDocumentMetadata();
    }

    public DocumentId DocumentId => _document.DocumentId;
    public TextDocument Document => _document;
    public Observable<Unit> FocusRequested => _focusRequested;
    public Observable<Unit> GoToLineOpened => _goToLineOpened;

    [ObservableProperty]
    public partial bool IsGoToLineOpen { get; private set; }

    [ObservableProperty]
    public partial string GoToLineText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GoToLineInfoText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoToLineOutline))]
    public partial string? GoToLineError { get; private set; }

    public OutlineKind GoToLineOutline => GoToLineError is null ? OutlineKind.None : OutlineKind.Error;

    [ObservableProperty]
    public partial EditorSession EditorSession { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWordWrapEnabled))]
    public partial EditorViewOptions ViewOptions { get; private set; } = EditorViewOptions.Default;

    public bool IsWordWrapEnabled => ViewOptions.WrapMode != EditorWrapMode.Off;

    [ObservableProperty]
    public partial string CaretPositionText { get; private set; } = "Ln 1, Col 1";

    [ObservableProperty]
    public partial string IndentationLabel { get; private set; } = "Spaces: 4";

    [ObservableProperty]
    public partial bool InsertSpaces { get; private set; } = true;

    [ObservableProperty]
    public partial int TabSize { get; private set; } = 4;

    [ObservableProperty]
    public partial string LineEndingLabel { get; private set; } = "LF";

    [ObservableProperty]
    public partial bool IsMixedLineEndings { get; private set; }

    [ObservableProperty]
    public partial bool ShowMixedLineEndingsBanner { get; private set; }

    [ObservableProperty]
    public partial string MixedLineEndingsBannerText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EncodingLabel { get; private set; } = "UTF-8";

    [ObservableProperty]
    public partial bool CanReopenFromStorage { get; private set; }

    [ObservableProperty]
    public partial string ReopenWithEncodingHeader { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SaveWithEncodingHeader { get; private set; } = string.Empty;

    public ImmutableArray<TextEncodingOption> EncodingOptions => TextEncodingCatalog.CommonOptions;
    public ImmutableArray<TextEncodingMenuItem> ReopenEncodingItems { get; }
    public ImmutableArray<TextEncodingMenuItem> SaveEncodingItems { get; }

    private void ObserveSetting<T>(ReadOnlyReactiveProperty<T> settingFeed) =>
        _subscriptions.Add(settingFeed.Skip(1).Subscribe(_ => PostToUi(ApplyEditorSettings)));

    private void PostToUi(Action action) => _document.EditorDocument.PostToUi(action);

    private void OnLocaleChanged()
    {
        if (_disposed)
            return;

        UpdateIndentationLabel();
        ProjectDocumentMetadata();
        UpdateCaretStatus(EditorSession.State.CurrentValue);
        UpdateGoToLineFeedback();
        OnPropertyChanged(string.Empty);
    }

    public void NavigateToLineColumn(int oneBasedLine, int oneBasedColumn = 1)
    {
        if (_disposed)
            return;

        var text = EditorSession.Current.Text;
        int line = Math.Clamp(oneBasedLine - 1, 0, Math.Max(0, text.LineCount - 1));
        int col = Math.Max(0, oneBasedColumn - 1);
        ByteOffset target = text.ToByteOffset(new TextPosition(line, col));
        EditorSession.Execute(new SetSelections(SelectionSet.Caret(target)));
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand]
    public void GoToLine()
    {
        if (_disposed)
            return;

        var viewState = EditorSession.State.CurrentValue;
        var pos = viewState.Text.ToPosition(viewState.Selections.Primary.Head);

        _suppressGoToLineFeedback = true;
        GoToLineText = $"{pos.Line + 1}:{pos.Column + 1}";
        _suppressGoToLineFeedback = false;

        GoToLineError = null;
        GoToLineInfoText = FormatGoToLineCurrent(viewState);
        IsGoToLineOpen = true;
        _goToLineOpened.OnNext(Unit.Default);
    }

    [RelayCommand]
    public void CommitGoToLine()
    {
        if (_disposed || !IsGoToLineOpen)
            return;

        var viewState = EditorSession.State.CurrentValue;
        if (!TryParseGoToLine(viewState, GoToLineText, out int line, out int column, out _, out string? error))
        {
            GoToLineError = error;
            return;
        }

        DismissGoToLine();
        NavigateToLineColumn(line, column);
    }

    [RelayCommand]
    public void CloseGoToLine()
    {
        if (!IsGoToLineOpen)
            return;

        DismissGoToLine();
        _focusRequested.OnNext(Unit.Default);
    }

    public void DismissGoToLine()
    {
        if (!IsGoToLineOpen)
            return;

        IsGoToLineOpen = false;
        GoToLineError = null;
    }

    partial void OnGoToLineTextChanged(string value) => UpdateGoToLineFeedback();

    private void UpdateGoToLineFeedback()
    {
        if (_disposed || _suppressGoToLineFeedback || !IsGoToLineOpen)
            return;

        var viewState = EditorSession.State.CurrentValue;
        if (string.IsNullOrWhiteSpace(GoToLineText))
        {
            GoToLineError = null;
            GoToLineInfoText = FormatGoToLineCurrent(viewState);
        }
        else if (TryParseGoToLine(viewState, GoToLineText, out int line, out int column, out bool hasColumn, out string? error))
        {
            GoToLineError = null;
            GoToLineInfoText = hasColumn
                ? _localization.Format(L10n.TextEditorGotoLinePreviewColumn, ("line", line), ("column", column))
                : _localization.Format(L10n.TextEditorGotoLinePreviewLine, ("line", line));
        }
        else
        {
            GoToLineError = error;
            GoToLineInfoText = FormatGoToLineCurrent(viewState);
        }
    }

    private string FormatGoToLineCurrent(EditorSessionState viewState)
    {
        var pos = viewState.Text.ToPosition(viewState.Selections.Primary.Head);
        return _localization.Format(
            L10n.TextEditorGotoLineCurrent,
            ("line", pos.Line + 1),
            ("total", Math.Max(1, viewState.Text.LineCount)),
            ("column", pos.Column + 1));
    }

    public bool CanEditDocument => !_disposed && !_document.IsReadOnly.CurrentValue;

    public bool CanUndoDocument =>
        !_disposed &&
        !_document.IsReadOnly.CurrentValue &&
        _document.CanUndo.CurrentValue;

    public bool CanRedoDocument =>
        !_disposed &&
        !_document.IsReadOnly.CurrentValue &&
        _document.CanRedo.CurrentValue;

    private void NotifyEditorCommandsCanExecuteChanged()
    {
        if (_disposed)
            return;

        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        ReplaceCommand.NotifyCanExecuteChanged();
        ToggleLineCommentCommand.NotifyCanExecuteChanged();
        MoveLineUpCommand.NotifyCanExecuteChanged();
        MoveLineDownCommand.NotifyCanExecuteChanged();
        DuplicateLineDownCommand.NotifyCanExecuteChanged();
        DeleteLineCommand.NotifyCanExecuteChanged();
        JoinLinesCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUndoDocument))]
    public void Undo()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        _document.Undo();
    }

    [RelayCommand(CanExecute = nameof(CanRedoDocument))]
    public void Redo()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        _document.Redo();
    }

    [RelayCommand]
    public void Find()
    {
        if (_disposed)
            return;

        EditorSession.OpenSearch(expandReplace: false);
    }

    [RelayCommand(CanExecute = nameof(CanEditDocument))]
    public void Replace()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        EditorSession.OpenSearch(expandReplace: true);
    }

    [RelayCommand]
    public void SelectNextMatch()
    {
        if (_disposed)
            return;

        EditorSession.Execute(SelectNextOccurrence.Instance);
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand]
    public void AddCaretAbove()
    {
        if (_disposed)
            return;

        EditorSession.Execute(new AddCaretVertical(VerticalDirection.Up));
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand]
    public void AddCaretBelow()
    {
        if (_disposed)
            return;

        EditorSession.Execute(new AddCaretVertical(VerticalDirection.Down));
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand(CanExecute = nameof(CanEditDocument))]
    public void ToggleLineComment()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        EditorSession.Execute(new ToggleLineComment());
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand(CanExecute = nameof(CanEditDocument))]
    public void MoveLineUp()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        EditorSession.MoveLinesUp();
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand(CanExecute = nameof(CanEditDocument))]
    public void MoveLineDown()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        EditorSession.MoveLinesDown();
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand(CanExecute = nameof(CanEditDocument))]
    public void DuplicateLineDown()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        EditorSession.DuplicateLinesDown();
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand(CanExecute = nameof(CanEditDocument))]
    public void DeleteLine()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        EditorSession.DeleteSelectedLines();
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand(CanExecute = nameof(CanEditDocument))]
    public void JoinLines()
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        EditorSession.JoinSelectedLines();
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand]
    public void ToggleWordWrap()
    {
        if (_disposed)
            return;

        EditorWrapMode configured = _settings is not null
            ? _settings.Get(TextEditorSettings.WordWrap)
            : EditorWrapMode.Off;
        _wrapModeOverride = ViewOptions.WrapMode != EditorWrapMode.Off
            ? EditorWrapMode.Off
            : (configured != EditorWrapMode.Off ? configured : EditorWrapMode.Viewport);
        ApplyEditorSettings();
        _focusRequested.OnNext(Unit.Default);
    }

    [RelayCommand]
    public void UseSpacesIndentation() =>
        _document.SetIndentation(insertSpaces: true, _document.Indentation.CurrentValue.TabSize);

    [RelayCommand]
    public void UseTabsIndentation() =>
        _document.SetIndentation(insertSpaces: false, _document.Indentation.CurrentValue.TabSize);

    [RelayCommand]
    public void SetIndentationWidth(int width) =>
        _document.SetIndentation(_document.Indentation.CurrentValue.InsertSpaces, Math.Clamp(width, 1, 16));

    [RelayCommand]
    private void SelectTabWidthFromMenu(string? rawWidth)
    {
        if (int.TryParse(rawWidth, NumberStyles.Integer, CultureInfo.InvariantCulture, out int width))
            SetIndentationWidth(width);
    }

    [RelayCommand]
    public void ConvertIndentationToSpaces() =>
        ConvertDocumentIndentation(toSpaces: true);

    [RelayCommand]
    public void ConvertIndentationToTabs() =>
        ConvertDocumentIndentation(toSpaces: false);

    [RelayCommand]
    private void NormalizeToLf() => SelectLineEnding(LfLineEnding.Instance);

    [RelayCommand]
    private void NormalizeToCrLf() => SelectLineEnding(CrLfLineEnding.Instance);

    [RelayCommand]
    private void DismissMixedBanner()
    {
        _mixedBannerDismissed = true;
        ShowMixedLineEndingsBanner = false;
    }

    [RelayCommand]
    private void SaveWithEncoding(TextEncodingOption? option)
    {
        if (_disposed || option is null || _document.IsReadOnly.CurrentValue)
            return;

        _document.SetEncoding(option.WebName, option.HasBom);
    }

    [RelayCommand]
    private async Task ReopenWithEncodingAsync(TextEncodingOption? option)
    {
        if (_disposed || option is null)
            return;

        var resource = _document.Resource.CurrentValue;
        if (resource.Scheme == ResourceScheme.Untitled)
        {
            SaveWithEncoding(option);
            return;
        }

        var info = _context.Document.CurrentValue;
        if (info.IsDirty)
        {
            var confirmed = await _dialogs.ConfirmAsync(
                _localization.Format(L10n.PromptReloadDiscardMessage, ("title", info.Title)),
                _localization[L10n.PromptReloadDiscardTitle],
                confirmText: _localization[L10n.EditorExternalActionReload],
                cancelText: _localization[L10n.CommonCancel]);
            if (!confirmed || _disposed)
                return;
        }

        _encodingPreferences.SetPreferredEncoding(resource, option.WebName, option.HasBom);
        var reloadResult = await _context.ReloadAsync();
        if (reloadResult.Value is DocumentReloadRejected(var message))
            _notifications.Post(info.Title, message, NotificationSeverity.Error);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
            return ValueTask.CompletedTask;

        _disposed = true;
        _subscriptions.Dispose();
        _focusRequested.Dispose();
        _goToLineOpened.Dispose();
        EditorSession.Dispose();
        return ValueTask.CompletedTask;
    }

    public static ChangeSet ComputeMinimalChangeSet(Rope current, Rope target) =>
        TextDocument.ComputeMinimalChangeSet(current, target);

    private void ApplyEditorSettings()
    {
        if (_disposed)
            return;

        double fontSize = _settings is not null
            ? Math.Clamp(_settings.Get(TextEditorSettings.FontSize), 9.0, 36.0)
            : 13.5;
        double lineHeight = _settings is not null
            ? Math.Clamp(_settings.Get(TextEditorSettings.LineHeight), 1.1, 2.5)
            : 1.45;
        TextLineNumberMode lineNumberMode = _settings is not null
            ? _settings.Get(TextEditorSettings.LineNumbers)
            : TextLineNumberMode.Regular;
        bool showIndentGuides = _settings is null || _settings.Get(TextEditorSettings.ShowIndentGuides);
        bool showWhitespace = _settings is not null && _settings.Get(TextEditorSettings.ShowWhitespace);
        bool highlightActiveLine = _settings is null || _settings.Get(TextEditorSettings.HighlightActiveLine);
        bool autoClosePairs = _settings is null || _settings.Get(TextEditorSettings.AutoClosePairs);
        EditorWrapMode wrapMode = _wrapModeOverride
            ?? (_settings is not null ? _settings.Get(TextEditorSettings.WordWrap) : EditorWrapMode.Off);
        int wrapColumn = _settings is not null
            ? Math.Clamp(_settings.Get(TextEditorSettings.WordWrapColumn), 40, 400)
            : 100;

        var indent = _document.Indentation.CurrentValue;
        var editing = new TextEditingOptions(
            TabSize: indent.TabSize,
            InsertSpaces: indent.InsertSpaces,
            AutoClosePairs: autoClosePairs);

        ViewOptions = EditorViewOptions.Default with
        {
            FontSize = fontSize,
            LineHeightMultiplier = lineHeight,
            ShowLineNumbers = lineNumberMode != TextLineNumberMode.Hidden,
            RelativeLineNumbers = lineNumberMode == TextLineNumberMode.Relative,
            ShowIndentGuides = showIndentGuides,
            ShowWhitespace = showWhitespace,
            HighlightActiveLine = highlightActiveLine,
            WrapMode = wrapMode,
            WrapColumn = wrapColumn
        };

        EditorSession.EditingOptions = editing;
        UpdateIndentationLabel();
    }

    private void UpdateIndentationLabel()
    {
        var indent = _document.Indentation.CurrentValue;
        InsertSpaces = indent.InsertSpaces;
        TabSize = indent.TabSize;
        IndentationLabel = indent.InsertSpaces
            ? _localization.Format(L10n.TextEditorIndentSpaces, ("size", indent.TabSize))
            : _localization.Format(L10n.TextEditorIndentTabs, ("size", indent.TabSize));
    }

    private void ConvertDocumentIndentation(bool toSpaces)
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        int tabSize = Math.Clamp(_document.Indentation.CurrentValue.TabSize, 1, 16);
        _document.SetIndentation(insertSpaces: toSpaces, tabSize);

        var text = _document.CurrentText;
        if (text.ByteLength.Value == 0)
            return;

        var splices = ImmutableArray.CreateBuilder<Splice>();
        for (int lineIdx = 0; lineIdx < text.LineCount; lineIdx++)
        {
            var lineSpan = text.GetLineSpan(lineIdx);
            string line = text.Slice(lineSpan).ToString();
            int wsLen = 0;
            int visualCols = 0;

            while (wsLen < line.Length && (line[wsLen] == ' ' || line[wsLen] == '\t'))
            {
                visualCols += line[wsLen] == '\t'
                    ? (tabSize - (visualCols % tabSize))
                    : 1;
                wsLen++;
            }

            if (wsLen == 0)
                continue;

            string currentIndent = line[..wsLen];
            string targetIndent = toSpaces
                ? new string(' ', visualCols)
                : string.Concat(new string('\t', visualCols / tabSize), new string(' ', visualCols % tabSize));

            if (!string.Equals(currentIndent, targetIndent, StringComparison.Ordinal))
            {
                ByteOffset spliceStart = lineSpan.Start;
                var deleted = text.Slice(new Interval<ByteOffset>(spliceStart, new ByteOffset(spliceStart.Value + wsLen)));
                var inserted = Rope.FromChars(targetIndent.AsSpan());
                splices.Add(new Splice(spliceStart, deleted, inserted));
            }
        }

        if (splices.Count > 0)
        {
            var changeSet = ChangeSet.Create(text.ByteLength, splices.ToImmutable().AsSpan());
            _document.ApplyChange(changeSet);
        }

        _focusRequested.OnNext(Unit.Default);
    }

    private void SelectLineEnding(TextLineEndingMode mode)
    {
        if (_disposed || _document.IsReadOnly.CurrentValue)
            return;

        _document.SetLineEnding(mode);
    }

    private void OnEditorStateChanged(EditorSessionState viewState)
    {
        if (_disposed)
            return;

        UpdateCaretStatus(viewState);
    }

    private void UpdateCaretStatus(EditorSessionState viewState)
    {
        if (viewState.Selections.Count > 1)
        {
            CaretPositionText = _localization.Format(
                L10n.TextEditorCaretMulti,
                ("count", viewState.Selections.Count));
            return;
        }

        var primary = viewState.Selections.Primary;
        var pos = viewState.Text.ToPosition(primary.Head);
        if (!primary.IsCaret)
        {
            int selectedChars = viewState.Text.Slice(primary.Span).Utf16Length.Value;
            CaretPositionText = _localization.Format(
                L10n.TextEditorCaretSelected,
                ("line", pos.Line + 1),
                ("column", pos.Column + 1),
                ("chars", selectedChars));
        }
        else
        {
            CaretPositionText = _localization.Format(
                L10n.TextEditorCaretStatus,
                ("line", pos.Line + 1),
                ("column", pos.Column + 1));
        }
    }

    private void ProjectDocumentMetadata()
    {
        if (_disposed)
            return;

        var lineEnding = _document.LineEnding.CurrentValue;
        var encodingName = _document.EncodingName.CurrentValue;
        var hasBom = _document.HasBom.CurrentValue;
        var resource = _document.Resource.CurrentValue;

        UpdateCaretStatus(EditorSession.State.CurrentValue);
        UpdateIndentationLabel();

        LineEndingLabel = lineEnding.DisplayLabel;
        IsMixedLineEndings = lineEnding.IsMixed;
        EncodingLabel = TextEncodingCatalog.FormatDisplayLabel(encodingName, hasBom);
        CanReopenFromStorage = resource.Scheme != ResourceScheme.Untitled;
        ReopenWithEncodingHeader = _localization[L10n.TextEditorReopenEncoding];
        SaveWithEncodingHeader = _localization[L10n.TextEditorSaveEncoding];

        if (lineEnding.IsMixed)
        {
            var dominant = lineEnding.EffectiveLineEnding == LineEnding.CrLf ? "CRLF" : "LF";
            MixedLineEndingsBannerText = _localization.Format(L10n.TextEditorMixedLineEndingsBanner, ("target", dominant));
            ShowMixedLineEndingsBanner = !_mixedBannerDismissed;
        }
        else
        {
            _mixedBannerDismissed = false;
            ShowMixedLineEndingsBanner = false;
            MixedLineEndingsBannerText = string.Empty;
        }
    }

    private bool TryParseGoToLine(
        EditorSessionState viewState,
        string raw,
        out int line,
        out int column,
        out bool hasColumn,
        out string? error)
    {
        line = 1;
        column = 1;
        hasColumn = false;
        error = null;

        var span = raw.AsSpan().Trim();
        int sep = span.IndexOf(':');
        var lineSpan = sep < 0 ? span : span[..sep].Trim();
        var columnSpan = sep < 0 ? default : span[(sep + 1)..].Trim();
        hasColumn = sep >= 0;

        if (!int.TryParse(lineSpan, NumberStyles.None, CultureInfo.InvariantCulture, out line) ||
            (hasColumn && !int.TryParse(columnSpan, NumberStyles.None, CultureInfo.InvariantCulture, out column)))
        {
            error = _localization[L10n.TextEditorGotoLineErrorFormat];
            return false;
        }

        int total = Math.Max(1, viewState.Text.LineCount);
        if (line < 1 || line > total)
        {
            error = _localization.Format(L10n.TextEditorGotoLineErrorLine, ("total", total));
            return false;
        }

        if (hasColumn)
        {
            string lineText = viewState.Text.Slice(viewState.Text.GetLineSpan(line - 1)).ToString().TrimEnd('\r', '\n');
            int maxColumn = lineText.Length + 1;
            if (column < 1 || column > maxColumn)
            {
                error = _localization.Format(L10n.TextEditorGotoLineErrorColumn, ("max", maxColumn));
                return false;
            }
        }

        return true;
    }
}
